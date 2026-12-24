using AngleSharp.Dom.Events;
using Microsoft.VisualBasic;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Net.Mime;
using Npgsql;
using System.Runtime.CompilerServices;
using System.Globalization;
using System.Text.RegularExpressions;

string? webhookUrl;

try
{
    webhookUrl = Environment.GetEnvironmentVariable("DISCORD_WEBHOOK_URL");

    // as I entered the $env:DISCORD_WEBHOOK_URL = "TheURL" in the terminal earlier, the url is stored as a variable and the environment line uses the value
    //$env: is for windows (powershell), I am now on linux(bash) so export variable='input' is used

    //this is to improve security, so the webhook url stays outside the source code
    if (string.IsNullOrWhiteSpace(webhookUrl))
    {
        throw new Exception("no url is provided");
    }
}
catch (Exception ex)
{
    throw new Exception("Error with webhook url", ex);
}

string? SupabasePassword;

SupabasePassword = Environment.GetEnvironmentVariable("Supabase_password");
//enter export Supabase_password='thePassword' in bash terminal, env for powershell

if (string.IsNullOrEmpty(SupabasePassword))
{
    throw new Exception("Password can't be empty");
}


NpgsqlConnectionStringBuilder builder = new NpgsqlConnectionStringBuilder(); //object that stores supabase connection details

builder.Host = "aws-1-eu-west-2.pooler.supabase.com";
builder.Port = 5432;
builder.Database = "postgres";
builder.Username = "work_experience_scraper.mtrxturdxtdcztzydvak"; //an account I created within supabase that has no admin access and only access to the two work experience tables
builder.Password = SupabasePassword; //password for the account

builder.SslMode = SslMode.VerifyFull; //enable ssl, so traffic is encrypted and verify server certificate.
// Trust the Supabase CA for this connection and keep hostname verification enabled.
builder.RootCertificate = Path.Combine(AppContext.BaseDirectory, "prod-supabase.cer");


string formattedInfo = builder.ConnectionString; //turn the connection info provided above to a single formatted string

await using NpgsqlConnection connector = new NpgsqlConnection(formattedInfo); //an object used for connection to database, log in details are passed in.

//dispose the connector object when it leaves the scope or there is an exception
await connector.OpenAsync(); //start the database connection using the formattedInfo data


List<string> previousLinks = new List<string>();

//keep the original UpTree date and time for the Discord message
Dictionary<string, string> displayDates = new Dictionary<string, string>();

bool invalidUpTree = false;
bool invalidFutures = false;

{
    //this line creates an sql command as an object
    await using NpgsqlCommand command = new NpgsqlCommand(
        "SELECT link FROM public.work_experience WHERE link IS NOT NULL;",
        connector);

    await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(); //Executes the SQL query and creates a reader to access the results

    while (await reader.ReadAsync()) //Moves to the next row and returns true, or false if no rows remain
    {
        previousLinks.Add(reader.GetString(0)); //get the first column of the current row which is the link
    }
}

//both command and reader are put inside a scope {} because another command will be used below
//Npgsql allows only one active operation on the same connection, so the command and reader will be disposed when leaving this scope because of await using


//Create the object that sends HTTP requests.
using HttpClient client = new HttpClient();


async Task<(bool sent, int attempts, string? error)> Sending(
    string platform,
    string name,
    string date,
    string link,
    string? organisation = null,
    string? type = null,
    string? sector = null,
    string? days = null)
    //the first 4 parameters are common for both but the rest will be null for uptree
{
    //can't send all at once because discord have limit on character per message

    bool sent = false; //used to show if the current event is successfully sent or not

    int attempts = 0;
    string? error = null;

    string Description;

    if (platform.ToLower() == "uptree")
    {
        Description = $"**Platform** = {platform}\n**Date** = {date}";
    }
    else
    {
        if (string.IsNullOrEmpty(sector))
        {
            sector = "Not specified"; //this prevents sector from being blank
        }

        string duration = string.IsNullOrWhiteSpace(days)
            ? "Not specified"
            : $"{days} days";

        Description = $"**Platform** = {platform}\n\n**Organisation** = {organisation} \n**Date** = {date} \u2003\u2003**Duration** = {duration}\n\n **Type** = {type}\u2003\u2003**Sector** = {sector}";
        //u2003 for spacing
    }

    var message = new //the variable sent to discord
    {
        embeds = new[] //holds array of cards
        {
            new
            {
                title = name, //names like title and url are fixed because discord require json in specific format
                description = Description,
                url = link
            }
        }
    };

    for (int i = 0; i < 3; i++) //max three tries per request
    {
        try
        {
            attempts++;

            //message is like an object and content is a variable inside the object
            //the reason why this is used over pure string is because discord requires json format, when i try to send a string alone, it returns 400 bad request

            using HttpResponseMessage response = await client.PostAsJsonAsync(
                webhookUrl + "?wait=true", message); //response stores discord's http response

            //client sends the message to the webhookurl
            //using automatically removes the resources in response when the current scope ends, just like the using statement in streamwriter

            response.EnsureSuccessStatusCode(); //continues if the HTTP status code indicates success (200–299), otherwise throws an exception.

            Console.WriteLine("sent");

            sent = true;

            await Task.Delay(2000);

            break;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            //avoid storing webhook urls or tokens in the error message

            error = ex is HttpRequestException http && http.StatusCode.HasValue
                ? $"Discord HTTP {(int)http.StatusCode.Value}"
                : ex.GetType().Name;

            Console.WriteLine(error);

            if (i < 2)
            {
                await Task.Delay(10000); //10 seconds delay to avoid rate limit
            }
        }
    }

    //return whether it was successfully sent, how many attempts and any error
    return (sent, attempts, sent ? null : error);
}


UpTreeScraper uptree = new UpTreeScraper(); //object for the UpTree scraper

async Task UpTree()
{
    Stopwatch timer = new Stopwatch();
    timer.Start();

    //start the scraping
    await uptree.main(previousLinks);

    timer.Stop();

    Console.WriteLine($"UpTree scraping run time - {(double)timer.ElapsedMilliseconds / 1000} seconds");

    List<UpTreeScraper.Events> uptreeEvents = uptree.ListOfEvents;

    foreach (var k in uptreeEvents)
    {
        //convert the scraped date into DateOnly before inserting into Supabase

        if (!EventDate.TryRead(k.Date, out DateOnly start))
        {
            Console.Error.WriteLine($"Invalid UpTree date for {k.Link}: {k.Date}");

            invalidUpTree = true;

            continue; //skip this event without stopping the entire scraper
        }

        await UpTreeSaveEvents(k.Name, start, k.Link);

        //keep the original date including the time for Discord
        displayDates[k.Link] = k.Date;
    }
}


FuturesForAllScraper futures = new FuturesForAllScraper();

async Task FuturesForAll()
{
    Stopwatch timer2 = new Stopwatch();
    timer2.Start();

    //start the scraping
    await futures.main(previousLinks);

    timer2.Stop();

    Console.WriteLine($"Futures for all scraping run time - {(double)timer2.ElapsedMilliseconds / 1000} seconds");

    List<FuturesForAllScraper.Event> futuresEvents = futures.listOfEvents;

    foreach (var k in futuresEvents)
    {
        if (!EventDate.TryRead(k.StartDate, out DateOnly start))
        {
            Console.Error.WriteLine($"Invalid Futures date for {k.Link}: {k.StartDate}");

            invalidFutures = true;

            continue;
        }

        //convert the string into an integer
        //if the duration is missing, store null instead of crashing the scraper

        int? days = int.TryParse(k.Days, out int duration)
            ? duration
            : null;

        await FuturesSaveEvents(
            k.EventName,
            start,
            k.Link,
            k.OrganisationName,
            k.Type,
            k.Sector,
            days);
    }

    //FuturesSaveCurrentLinks(futures.CurrentLinks);
}


async Task FuturesSaveEvents(
    string EventName,
    DateOnly Start,
    string link,
    string organisation,
    string type,
    string sector,
    int? days)
{
    //insert into the work experience table
    //RETURNING id gets the automatically generated id of the new event
    //that id is then used to create a pending delivery record
    //ON CONFLICT prevents duplicate links from being inserted

    await using NpgsqlCommand command = new NpgsqlCommand(
        """
        WITH added AS (
            INSERT INTO public.work_experience
            (platform, name, date, link, organisation, type, sector, days)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
            ON CONFLICT (link) DO NOTHING
            RETURNING id
        )
        INSERT INTO public.work_experience_delivery
        (work_experience_id, status, attempt_count)
        SELECT id, 'pending', 0 FROM added;
        """,
        connector);

    //values for each field, in order

    command.Parameters.AddWithValue("FuturesForAll");
    command.Parameters.AddWithValue(EventName);
    command.Parameters.AddWithValue(Start);
    command.Parameters.AddWithValue(link);
    command.Parameters.AddWithValue(organisation);
    command.Parameters.AddWithValue(type);
    command.Parameters.AddWithValue(sector);

    command.Parameters.AddWithValue(
        NpgsqlTypes.NpgsqlDbType.Integer,
        (object?)days ?? DBNull.Value);

    await command.ExecuteNonQueryAsync(); //execute command
}


//same structure as FuturesSaveEvents
async Task UpTreeSaveEvents(string EventName, DateOnly Start, string link)
{
    await using NpgsqlCommand command = new NpgsqlCommand(
        """
        WITH added AS (
            INSERT INTO public.work_experience
            (platform, name, date, link)
            VALUES ($1, $2, $3, $4)
            ON CONFLICT (link) DO NOTHING
            RETURNING id
        )
        INSERT INTO public.work_experience_delivery
        (work_experience_id, status, attempt_count)
        SELECT id, 'pending', 0 FROM added;
        """,
        connector);

    command.Parameters.AddWithValue("UpTree");
    command.Parameters.AddWithValue(EventName);
    command.Parameters.AddWithValue(Start);
    command.Parameters.AddWithValue(link);

    await command.ExecuteNonQueryAsync();
}


/*
//save the links of the current run
void UpTreeSaveCurrentLinks()
{
    using (StreamWriter writer = new StreamWriter("EventLinks.txt",false))
    //overwrite mode so it removes the existing links in the file
    {
        foreach (var k in uptree.CurrentLinks)
        {
            writer.WriteLine(k); //save only the link, so this can be used to filter which ones are new later
        }
    }
}


void FuturesSaveCurrentLinks(List<string> listOfLinks)
{
    using (StreamWriter writer = new StreamWriter("EventLinks2.txt",false))
    {
        foreach (string link in listOfLinks)
        {
            writer.WriteLine(link);
        }
    }
}
*/


//this replaces the previous failedEvents.txt recovery system
//retrieve both newly added events and previously failed deliveries from Supabase

async Task<bool> Recovery()
{
    bool failure = false;

    try
    {
        List<long> pending = new List<long>();

        //get the id of each delivery that has not been successfully sent

        {
            await using NpgsqlCommand command = new NpgsqlCommand(
                """
                SELECT id
                FROM public.work_experience_delivery
                WHERE status IN ('pending', 'failed')
                ORDER BY id;
                """,
                connector);

            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();

            while (await reader.ReadAsync())
            {
                pending.Add(reader.GetInt64(0));
            }
        }

        foreach (long id in pending)
        {
            //start a transaction for this individual delivery
            await using var transaction = await connector.BeginTransactionAsync();

            //JOIN allows us to retrieve information from both tables using the foreign key
            //FOR UPDATE locks the delivery record while it is being processed
            //SKIP LOCKED avoids another running scraper processing the same locked record

            await using NpgsqlCommand command = new NpgsqlCommand(
                """
                SELECT w.platform, w.name, w.date, w.link,
                       w.organisation, w.type, w.sector, w.days
                FROM public.work_experience_delivery d
                JOIN public.work_experience w
                ON w.id = d.work_experience_id
                WHERE d.id = $1
                AND d.status IN ('pending', 'failed')
                FOR UPDATE OF d SKIP LOCKED;
                """,
                connector,
                transaction);

            command.Parameters.AddWithValue(id);

            string platform;
            string name;
            string date;
            string link;

            string? organisation;
            string? type;
            string? sector;
            string? days;

            {
                await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();

                if (!await reader.ReadAsync())
                {
                    continue;
                }

                platform = reader.GetString(0);
                name = reader.GetString(1);
                link = reader.GetString(3);

                //use the original UpTree date if available, otherwise use the date stored in Supabase

                date = displayDates.GetValueOrDefault(link)
                    ?? reader.GetFieldValue<DateOnly>(2).ToString(
                        "yyyy-MM-dd",
                        CultureInfo.InvariantCulture);

                //these fields can be null because UpTree does not provide them

                organisation = reader.IsDBNull(4) ? null : reader.GetString(4);
                type = reader.IsDBNull(5) ? null : reader.GetString(5);
                sector = reader.IsDBNull(6) ? null : reader.GetString(6);
                days = reader.IsDBNull(7) ? null : reader.GetInt32(7).ToString();
            }

            //send the opportunity to Discord

            var result = await Sending(
                platform,
                name,
                date,
                link,
                organisation,
                type,
                sector,
                days);

            //update the delivery record depending on whether the message was successfully sent

            await using NpgsqlCommand update = new NpgsqlCommand(
                """
                UPDATE public.work_experience_delivery
                SET status = CASE WHEN $1 THEN 'sent' ELSE 'failed' END,
                    attempt_count = attempt_count + $2,
                    sent_at = CASE WHEN $1 THEN now() ELSE NULL END,
                    last_error = $3
                WHERE id = $4;
                """,
                connector,
                transaction);

            update.Parameters.AddWithValue(result.sent);
            update.Parameters.AddWithValue(result.attempts);

            update.Parameters.AddWithValue(
                NpgsqlTypes.NpgsqlDbType.Text,
                (object?)result.error ?? DBNull.Value);

            update.Parameters.AddWithValue(id);

            int affectedRows = await update.ExecuteNonQueryAsync();

            if (affectedRows != 1)
            {
                throw new InvalidOperationException(
                    $"Could not record delivery {id}");
            }

            await transaction.CommitAsync(); //save the changes to the database

            if (!result.sent)
            {
                failure = true;
            }
        }

        return failure;
    }
    catch (Exception ex)
    {
        Console.WriteLine(ex);

        return true; //there is failure in dc sending
    }
}


bool upTreeFailed = true;
bool futuresFailed = true;

try //even if one scraper is not working, its errors don't stop the program
{
    await UpTree();

    upTreeFailed = invalidUpTree || uptree.FailedPages.Count > 0;
    //check if there are pages that it skipped or dates it couldn't convert
}
catch (Exception ex)
{
    Console.WriteLine($"UpTree failed {ex}");
}


try
{
    await FuturesForAll();

    futuresFailed = invalidFutures;

    //no check of failed pages needed for futures because it returns an error instantly when there is a page failure unlike uptree that would skip and go to next page
    //different architecture of the two scrapers make it confusing
}
catch (Exception ex)
{
    Console.WriteLine($"Futures for all failed {ex}");
}


//send all pending and previously failed opportunities
bool dcSending = await Recovery();


if (upTreeFailed && futuresFailed && dcSending)
{
    Console.WriteLine("FAILED: both scrapers and discord sending failed");

    Environment.ExitCode = 5;
    //tells github action the run ended with an error, so the workflow shows a red cross even if the code runs
}
else if (upTreeFailed && futuresFailed)
{
    Console.WriteLine("FAILED: both scrapers failed");

    Environment.ExitCode = 4;
}
else if ((upTreeFailed || futuresFailed) && dcSending)
{
    Console.WriteLine("PARTIAL SUCCESS: one scraper and discord sending failed");

    Environment.ExitCode = 3;
}
else if (dcSending)
{
    Console.WriteLine("PARTIAL SUCCESS: discord sending failed");

    Environment.ExitCode = 2;
}
else if (upTreeFailed || futuresFailed)
{
    Console.WriteLine("PARTIAL SUCCESS: one scraper failed");

    Environment.ExitCode = 1; //red cross
}
else
{
    Console.WriteLine("SUCCESS: both scrapers completed");

    Environment.ExitCode = 0; //0 indicates no error so the workflow will be green
}

//idea is to signal error in that run whilst allowing the code to run without stopping


//convert the different date formats from UpTree and FuturesForAll into DateOnly

internal static class EventDate
{
    public static bool TryRead(string? text, out DateOnly date)
    {
        date = default;

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string value = text.Trim();

        //FuturesForAll sometimes provides a full timestamp
        //example 2026-11-12T00:00:00+00:00

        if (value.Length > 10 &&
            value[10] == 'T' &&
            DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal,
                out var timestamp))
        {
            date = DateOnly.FromDateTime(timestamp.DateTime);

            return true;
        }

        //UpTree example Fri 13th Nov 2026 @ 10:00 AM

        value = value.Split('@', 2)[0].Trim(); //remove the time

        value = Regex.Replace(
            value,
            @"(?<=\d)(st|nd|rd|th)\b",
            "",
            RegexOptions.IgnoreCase);

        //remove st, nd, rd and th from the date

        string[] formats =
        {
            "yyyy-MM-dd",
            "d/M/yyyy",
            "ddd d MMM yyyy",
            "ddd d MMMM yyyy",
            "dddd d MMMM yyyy",
            "d MMM yyyy",
            "d MMMM yyyy"
        };

        return DateOnly.TryParseExact(
            value,
            formats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AllowWhiteSpaces,
            out date);
    }
}
