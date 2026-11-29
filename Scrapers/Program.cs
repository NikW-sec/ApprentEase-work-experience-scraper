using AngleSharp.Dom.Events;
using Microsoft.VisualBasic;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Net.Mime;

string? webhookUrl;
try
{
     webhookUrl = Environment.GetEnvironmentVariable("DISCORD_WEBHOOK_URL");
     // as I entered the $env:DISCORD_WEBHOOK_URL = "TheURL" in ther terminal eariler, the url is stored as an variable and the envrironment line uses the value
     //this is to improve security, so the webhook url stays local and others can't see it 
     if (string.IsNullOrWhiteSpace(webhookUrl))
    {
        throw new Exception ("no url is provided");
    }
}
        
catch (Exception ex)
{
  throw new Exception("Error with webhook url ");
}




// Create the object that sends HTTP requests.
using HttpClient client = new HttpClient();

async Task<bool> Sending(string platform,string name,string date,string link, string? organisation= null,string? type = null, string? sector = null,string?days = null) // the first 4 parameters are common for both but the rest will be null for uptree
{
    //can't send all at once because discord have limit on character per message
    bool sent = false; //used to show if the current event is sucessfully sent or not
    
    string Description;
    if (platform.ToLower() == "uptree")
    {
        Description = $"**Platform** = {platform}\n**Date** = {date}";
    }
    else
    {
        if (string.IsNullOrEmpty(sector))
        {
            sector = "Not specified";  //this prevents setor from being blank
        }
        Description = $"**Platform** = {platform}\n\n**Organisation** = {organisation} \n**Date** = {date} \u2003\u2003**Duration** = {days} days\n\n **Type** = {type}\u2003\u2003**Sector** = {sector}";  // u2003 for spacing
    }
    var message = new //the variable sent to discord
    {
        embeds = new[] //holds array of cards
        {
            new
            {
                title = name,   //names like title and url are fixed because discord require json in specific format
                description = Description,
                url = link
            }
        }
    };
    
    for (int i=0;i<3;i++)  //max three tries per request
    {
        try
        {
            //message is like an object and content is a variable inside the object
            //the reason why this is used over pure string is because discord requires json format, when i try to send a string alone, it returns 400 bad request
            using HttpResponseMessage response = await client.PostAsJsonAsync(webhookUrl + "?wait=true", message); //response store discord's http response
            //client send the message to the webhookurl 
            //using ,automatically removes the resources in response when the current scope ends, just like the using statment in streamwriter 
            response.EnsureSuccessStatusCode(); // continues if the HTTP status code indicates success (200–299), otherwise throws an exception.
        
            Console.WriteLine("sent");
            sent = true;
            await Task.Delay(2000);
            break;
        }
        catch (Exception ex)
        {
            
            Console.Write(ex);
            await Task.Delay(10000); //10 seconds delay to avoid rate limit

        }
    
    }
    if (sent == false)
    {
        using (StreamWriter writer = new StreamWriter("failedEvents.txt",true)) //append mode
        {
          
            writer.WriteLine($"{platform}||{name}||{date}||{link}||{organisation}||{type} ||{sector}||{days}"); //|| to seperate events so it can be splited later
            return false;
            
        }
    }

    return true;
}


UpTreeScraper uptree = new UpTreeScraper(); //object for the UpTree scraper
async Task UpTree()
{
    Stopwatch timer = new Stopwatch();
    timer.Start();
    await uptree.main();
    timer.Stop();
    Console.WriteLine($"UpTree scraping run time - {(double)timer.ElapsedMilliseconds/1000} seconds");
    List<UpTreeScraper.Events> uptreeEvents = uptree.ListOfEvents;
    foreach (var k in uptreeEvents)
    {
        await Sending("UpTree",k.Name,k.Date,k.Link);
    }
    UpTreeSaveCurrentLinks();
}


FuturesForAllScraper futures = new FuturesForAllScraper();
async Task FuturesForAll()
{
    Stopwatch timer2 = new Stopwatch();
    timer2.Start();
    await futures.main();
    timer2.Stop();
    Console.WriteLine($"Futures for all scraping run time - {(double)timer2.ElapsedMilliseconds/1000} seconds");
    List<FuturesForAllScraper.Event> futuresEvents = futures.listOfEvents;
    foreach(var k in futuresEvents)
    {
        await Sending("FuturesForAll",k.EventName,k.StartDate,k.Link,k.OrganisationName,k.Type,k.Sector,k.Days);
    }
    FuturesSaveCurrentLinks(futures.CurrentLinks); 
}




//save the links of the current run
void UpTreeSaveCurrentLinks()
    {
        
        using (StreamWriter writer = new StreamWriter("EventLinks.txt",false))  //overwrite mode so it removes the exisiting links in the file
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


async Task<bool> Recovery()
{
    List<string> stillFails = new List<string>(); 
    try
    {
        
        string? current;
        List<string> failEvents = new List<string>();
        
        using (StreamReader reader = new StreamReader("failedEvents.txt"))
        {
            current = reader.ReadLine();
           
            while (current != null)
            {
                if (!string.IsNullOrWhiteSpace(current))
                {
                    failEvents.Add(current);
                }

                current = reader.ReadLine();
            }
        }
            if (failEvents.Count ==0)
        {
            return false;
        }

            bool failure = false;
            foreach(string k in failEvents)
            {
                    List<string> oneEvent = k.Split("||").ToList();
                    if (oneEvent.Count == 4)
                    {
                    
                         if(await Sending(oneEvent[0],oneEvent[1],oneEvent[2],oneEvent[3]) ) //the position will match the parameters of sending
                        {
                            continue;
                        }
                        else
                        {
                            stillFails.Add(string.Join("||",oneEvent));
                            failure = true;
                        }
                       
                    }
                    else if (oneEvent.Count == 8)
                    {
                        
                      if(await Sending(oneEvent[0],oneEvent[1],oneEvent[2],oneEvent[3],oneEvent[4],oneEvent[5],oneEvent[6],oneEvent[7]) )
                            {
            
                                continue;
                            }
                     else
                     {
                        stillFails.Add(k);
                        failure = true;
                     }
                    }
                    else  //incase there is a corruption that makes it either 8 or 4 field
                    {
                      stillFails.Add(k);
                      failure = true;
                    }
            }
            
            using (StreamWriter writer = new StreamWriter("failedEvents.txt"))
            {
                foreach (string i in stillFails)
                {
                    writer.WriteLine(i);
                }
            }
            
            return failure;
                    
                               
        
    }
    
    catch(Exception ex)
    {
        Console.WriteLine(ex);
        return true; //there is failure in dc sending
    }


    
}


bool upTreeFailed = true;
bool futuresFailed = true;

try //even if one scraper is not working, its errros doesn't stop the program
{
    
  
    await UpTree();
    upTreeFailed = uptree.FailedPages.Count > 0; //check if there are pages that it skiped
    
}
catch (Exception ex)
{

    Console.WriteLine($"UpTree failed {ex}");
}


try
{
 
 
 await FuturesForAll();
 futuresFailed = false; //no check of failed pages needed for future because return error instantly when there is a page failure unlike uptree that would skip and go to next page
 //different architecture of the two scrapers make it confusing

}
catch (Exception ex)
{
    Console.WriteLine($"Futures for all failed {ex}");
}

bool dcSending = await Recovery();


if (upTreeFailed && futuresFailed && dcSending)
{
    Console.WriteLine("FAILED: both scrapers and discord sending failed");
    Environment.ExitCode = 5;   //tells github action the run ended with an error, so the workflows shows a red cross even the code runs 
}
else if(upTreeFailed && futuresFailed)
{
    Console.WriteLine("FAILED: both scrapers failed");
    Environment.ExitCode = 4;
}
else if((upTreeFailed || futuresFailed)&& dcSending)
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
    Environment.ExitCode = 1;   //red cross
}
else
{
    Console.WriteLine("SUCCESS: both scrapers completed");
    
    Environment.ExitCode = 0;   //0 indicates no error so the workflow will be green
}
//idea is to signal error in that run whilst allowing the code to run without stopping










