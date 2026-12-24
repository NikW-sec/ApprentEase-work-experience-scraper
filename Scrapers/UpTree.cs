using System.Net.Http; //using the httpClient class
using System.Net;  //used when catching http exception
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using System.ComponentModel;
using AngleSharp.Dom.Events;
using System.Diagnostics.CodeAnalysis;
public class UpTreeScraper
{
    HttpClient client = new HttpClient();   //object used for the request later


    int MaxRequest = 0;  //this is to stop infinite loop when http request fail but is not 404

    public List<Events> ListOfEvents = new List<Events>(); //this stores only the new events
    public List<int> FailedPages = new List<int>(); //store the page number of failed pages

    


    public List<string> CurrentLinks = new List<string>();  //store links of this run



    List<string> PreviousLinks = new List<string>();   //this will store all the links that is in the previous runs
    /*
    void GetLastRun()
    {
        try    
        {
            using (StreamReader reader = new StreamReader("EventLinks.txt"))
            {
                string? PastLink = reader.ReadLine();
                while (PastLink!= null)
                {
                    PreviousLinks.Add(PastLink);
                    PastLink = reader.ReadLine();
                }
            

            }
        }
        catch (FileNotFoundException)  // catch error if the file does not exist, will happen in the first run
        {
            return; 
        }
    }

   */


    async Task<int> maxPage()
    {
        bool success = false;
        string? html;
        for (int i = 0;i<3;i++)
        {
          try
          {
           
            html = await client.GetStringAsync($"https://uptree.co/events");
            HtmlParser parser = new HtmlParser(); //creating parser object to help turn html text into structured elements
            var document = parser.ParseDocument(html);  //prase the html text
            var pagination = document.QuerySelector("#paginator_input");

            int maximumPage = int.Parse(
                pagination?.GetAttribute("max") ?? throw new Exception("Could not find the page limit.") //throw exception if getattribute max is null
            );

            if (maximumPage < 1)
            {
                throw new Exception("Invalid page limit.");
            }
            return maximumPage;
          }
          catch (Exception ex)
            {
                Console.WriteLine($"page limit attempt {i + 1} failed: {ex.Message}");
            }
          
        }
        throw new Exception("inital request failed");
        
    }

    async Task<bool> scraping()   //async to allow pause in this method
    {
       
       int MaximumPage = await maxPage();
       string url;
       string html;
        for (int i = 1;i< MaximumPage +1;i++)
        {
            if (FailedPages.Count ==3)
            {
                return false;
                //this ends the scrape and trigger saving links from previous and current run.
                
            }
            
            
            if (i ==1)
            {
                url = $"https://uptree.co/events";
            }
            else
            {
                url= $"https://uptree.co/events/?page={i}";
            }
            //the part above is to srape across all avilable pages

            
            try
            {   if (MaxRequest ==3) //max 3 retires per page
                {
                    MaxRequest = 0;
                    FailedPages.Add(i);
                    continue;
                }
                html = await client.GetStringAsync(url);   //await to wait for the operation before assigning value, getstringasync is to request for the html of website
            }
            catch (Exception ex)   //the http exception is sotred as ex
            {
                MaxRequest++;
                i--; //keeping the i on current page
                await Task.Delay(3000);  //pause the program for 3 seconds (3000 milli) to increase chance of recovery
                continue; //run the loop back to request again as there are still pages left
            }
    
        
            HtmlParser parser = new HtmlParser(); //creating parser object to help turn html text into structured element
            var document = parser.ParseDocument(html);  //prase the html text
           
            
            var programs = document.QuerySelectorAll(".listings-card");   // collect all class="listings-card" which represent one single program
           // if "lising-card" does not exist, programs will be empty
           if (programs.Length == 0) //if it is 0 length, html is not in right format or there is error
            {
                MaxRequest++;
                i--;
                continue;
            }
            
            foreach (var OneProgram in programs) 
            {
                var baseUri = new Uri("https://uptree.co/events/");
                try // in case there is a null error
                {
                    
                    var NameInfo  = OneProgram.QuerySelector(".listings-card__title"); //collect all the info between the <h3> and </h3> which includes all name infos
                    var DateInfo  = OneProgram.QuerySelector(".listings-card__subtitle"); 
                    var href = OneProgram.QuerySelector("a")?.GetAttribute("href");
                    if (string.IsNullOrWhiteSpace(href) || !Uri.TryCreate(baseUri,href,out var EventUri)) //check if href is empty and where it combines with the base uri to form a vaild url
                    {
                        if (!FailedPages.Contains(i))
                        {
                            FailedPages.Add(i);
                        }
                        continue;
                    }
                    
                    
                    var link = EventUri.AbsoluteUri;  //turns uri to string, ToString() not used as it could ignore special characters
                    if (NameInfo == null ||string.IsNullOrWhiteSpace(NameInfo.TextContent) || DateInfo == null ||string.IsNullOrWhiteSpace(DateInfo.TextContent) ) //the link one uses replace because it always has a prefix so check null alon won't work
                    {
                        Console.WriteLine($"Page {i}:  malform html");

                        if (!FailedPages.Contains(i))
                        {
                            FailedPages.Add(i);
                        }

                        continue;
                    }
                    
                    if (!(PreviousLinks.Contains(link) ||CurrentLinks.Contains(link))) //check if this is a new event
                    {
                        Events Object1 = new Events(NameInfo.TextContent.Trim(),DateInfo.TextContent.Trim(),link);  //create a new events object everytime, text content to include the text only and trim and remove whitespaces
                        ListOfEvents.Add(Object1); //add the current event object to the list
                    }
                    CurrentLinks.Add(link); //add to the links of this current run


                   
                    
                }
            
                catch (Exception ex)
                {
                    throw new Exception(ex.ToString());
        
                }
                
                
            }
            MaxRequest = 0;
        
        }
        return FailedPages.Count == 0;   //this is to prevent links went missing leading to duplicate posting, if this returns false, the file will save all links of last run + links of this run
    }

    void displayEvents()  //for local testing only, display all new events
    {
        foreach (var j in ListOfEvents)
        {
            Console.WriteLine(j.showEvent()); //j represent a single event object, and show event will display the content of that object
        }
    }


    void ClearLinks()
    {
        using (StreamWriter writer = new StreamWriter("EventLinks.txt",false))
        {
            writer.Write("");
        } 
    }


    




    string NumberAndError()
    {   
        if (FailedPages.Count != 0)
        {
            return $"UpTree - Total number of new events {ListOfEvents.Count}\n Failed pages = {string.Join(",",FailedPages)}";
        }
        else
        {
            return $"UpTree - Total number of new events {ListOfEvents.Count}";
        }
        
    }


    public async Task main(List<string> OldLinks)
    {

        ListOfEvents.Clear();
        FailedPages.Clear();
        CurrentLinks.Clear();
        PreviousLinks.Clear();

        //GetLastRun();
        PreviousLinks.AddRange(OldLinks); //replaces getlastrun, add range instead of assigning because repeated runs could clear the list
        bool sucessfull = await scraping();  // there is pause in this method so awair allows waiting
        //displayEvents();
        if (sucessfull == false)
        {
            foreach (string link in PreviousLinks)  //prevent duplicate posting by saving all links of previous run and current run
            {
                 if (!CurrentLinks.Contains(link)) //so one link only gets one copy
                {
                    CurrentLinks.Add(link);
                }
            }
        }

        Console.WriteLine(NumberAndError());
        

    }

    



    public class Events //storing event details
    {
        private string name;
        private string date;
        private string link;

        public string Name{get{return name;} }  // no setter is used so  the fields to read only
        public string Date{get{return date;} }
        public string Link{get{return link;} }


        public Events(string name, string date, string link)
        {
            this.name = name;
            this.date = date;
            this.link = link;
        }
        public string showEvent()
        {
            return $"{name}\n{date}\n{link}\n";
        }
    }
}
