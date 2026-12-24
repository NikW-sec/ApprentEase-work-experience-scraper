# ApprentEase Work Experience Scraper

An automated C# web scraper that collects work experience opportunities from multiple platforms using HTML parsing and API integration, then delivers new opportunities to the 7,000+ member ApprentEase Discord community through Discord webhooks and GitHub Actions.

## Features

- **Multiple sources:** Currently supports Uptree and Futures For All.
- **HTML parsing:** Uses AngleSharp and CSS selectors to extract opportunities from HTML pages.
- **API integration:** Processes JSON data from the Futures For All API.
- **Supabase:** Uses Npgsql to store opportunities and track Discord deliveries in a PostgreSQL database.
- **Duplicate detection:** Checks links against previous runs and the current run to avoid reposting opportunities.
- **Discord integration:** Posts new opportunities through Discord webhooks using formatted embeds.
- **Error handling:** Implements request retries, failed-page tracking and failed-message recovery.
- **Automated execution:** Uses scheduled GitHub Actions workflows to run the scraper weekly.
- **Security:** Stores the Discord webhook URL and database password in GitHub Actions Secrets.

## How It Works

### 1. Data Collection

**Uptree — HTML Parsing**

`HttpClient` sends GET requests to Uptree. AngleSharp parses the HTML, and CSS selectors locate the event cards and extract their names, dates and links.

The scraper follows Uptree's paged listings to collect opportunities across multiple pages.

**Futures For All — JSON API**

`HttpClient` sends GET requests to the Futures For All opportunities API. The scraper uses `System.Text.Json` to read the event name, organisation, type, sector, start date and duration.

It requests the next page while the API's `hasNextPage` property is `true`.

### 2. Supabase and Duplicate Detection

Supabase stores the opportunity details in [`work_experience`](Supabase_table_structure/work_experience_table.png) and the delivery status in [`work_experience_delivery`](Supabase_table_structure/work_experience_delivery_table.png). The two tables are linked by the opportunity ID. This lets the scraper retry a failed Discord message even if the listing has since been removed from the website.

At the start of each run, `Program.cs` uses Npgsql to retrieve the links stored in the `work_experience` table in Supabase. It passes the same list of links to both scrapers.

Each scraper checks whether a link has already been stored or collected during the current run. If so, it skips the opportunity.

The application saves each new opportunity and creates a corresponding record in `work_experience_delivery` with the status `pending`. A unique constraint on the `link` column prevents the same link from being inserted twice.

### 3. Discord Integration

The application retrieves pending and failed deliveries from Supabase and formats the opportunities as Discord embeds using the available event details. It sends each embed to the configured webhook with `HttpClient.PostAsJsonAsync()`.

The application makes up to three attempts to send each message per run. It updates the delivery status to `sent` or `failed` and records the number of attempts. The next run retries failed deliveries even if neither scraper finds any new opportunities.

### 4. GitHub Actions Automation

GitHub Actions runs the scraper on a temporary Ubuntu virtual machine using `runs-on: ubuntu-latest`. This allows the scraper to run without having to leave a local computer on.

The [YAML workflow](.github/workflows/scraper.yaml) runs every Monday at 10:00 am (Europe/London) and can also be triggered manually.

1. Checks out the `main` branch containing the source code.
2. Sets up the .NET 10 environment.
3. Passes the `DISCORD_WEBHOOK_URL` and `SUPABASE_PASSWORD` GitHub Actions secrets to the application as environment variables.
4. Runs the C# scraper and reports the result using the application's exit code.

The workflow only needs read access to the repository now that Supabase stores the opportunities and delivery records.

## Error Handling and Limitations

The application retries failed HTTP requests and Discord messages. If Uptree skips a page, the scraper records the page number and reports a partial failure. If one scraper fails, the other can still run.

The application uses different exit codes to distinguish a successful run with no new opportunities from a run where scraping or Discord delivery failed.

**Current limitations**

- The scraper skips an existing link even if the organisation has changed the event details.
- If Discord accepts a message but the database update fails, the scraper may post it again on the next run.
- Changes to the source websites or APIs may cause the scrapers to fail.

## Running Locally

You'll need the .NET 10 SDK, a Discord webhook URL and a Supabase database with the `work_experience` and `work_experience_delivery` tables set up.

If you're using your own Supabase project, update the connection details in `Program.cs`. Use a test Discord channel for the first run as the scraper treats every listing as new when the database is empty.

Set the webhook URL and database password as environment variables in PowerShell 7.1 or later.

```powershell
$env:DISCORD_WEBHOOK_URL = Read-Host "Discord webhook URL" -MaskInput
$env:Supabase_password = Read-Host "Supabase password" -MaskInput
```

Alternatively, use Bash.

```bash
read -rs -p "Discord webhook URL: " DISCORD_WEBHOOK_URL
echo
read -rs -p "Supabase password: " Supabase_password
echo
export DISCORD_WEBHOOK_URL Supabase_password
```

Run the application from the repository root in the same terminal.

```sh
dotnet run --project "Scrapers/ApprentEase Scraper.csproj"
```

---

## Project Structure

### Main Branch

```text
ApprentEase-work-experience-scraper/
│
├── .github/
│   └── workflows/
│       └── scraper.yaml              # GitHub Actions workflow
│
├── Supabase_table_structure/         # Screenshots of both database tables
│
├── Failure-logs/                     # Records of errors and issues
│
├── Scrapers/
│   ├── Program.cs                    # Main program
│   ├── UpTree.cs                     # Uptree scraper (HTML parsing)
│   ├── FuturesForAll.cs              # Futures For All scraper (JSON API)
│   ├── prod-supabase.cer             # Public root certificate for the database connection
│   └── ApprentEase Scraper.csproj    # .NET project configuration
│
├── test/                             # HTML/JSON captures, scraper outputs, Discord webhook testing screenshots
│
├── .gitignore                        # Files excluded from Git
├── LICENSE                           # Project licence
├── README.md                          # Project documentation
└── Resouces.md                        # Additional technical notes
```

### Data Branch

Earlier versions used the `data` branch to store previously collected links and failed Discord messages in text files. The current workflow no longer reads from or writes to this branch.
