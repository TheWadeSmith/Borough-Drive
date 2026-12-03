using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Networking;

// Photon returns OpenStreetMap places. Featured districts also work during a service outage.
internal sealed class AreaPlaceSearch : IDisposable
{
    internal sealed class Place
    {
        public string name, region, kind, municipality,countryCode;
        public string number,street,addressLocality,addressState,addressCountry,postcode;
        public double lat, lon;
        public int width, depth;
        public string Label => name + " · " + region;
    }
    [Serializable] sealed class Response { public Feature[] features; }
    [Serializable] sealed class Feature { public Properties properties; public Geometry geometry; }
    [Serializable] sealed class Geometry { public double[] coordinates; }
    [Serializable] sealed class Properties {
        public string name,street,housenumber,city,district,county,state,country,countrycode,postcode,type,osm_value;
        public double[] extent;
    }
    static Place Featured(string name,string region,double lat,double lon,int width,int depth)=>
        new Place{name=name,region=region,lat=lat,lon=lon,width=width,depth=depth,kind="Featured district"};
    static readonly Place[] FeaturedPlaces={
        Featured("Piccadilly Circus","London, England",51.51008,-.13445,800,720),
        Featured("Eiffel Tower","Paris, France",48.85832,2.29454,820,820),
        Featured("Financial District","Manhattan, New York",40.70535,-74.01055,620,400),
        Featured("Downtown Frederick","Frederick, Maryland",39.414176,-77.4109832,1200,960),
        Featured("State Circle","Annapolis, Maryland",38.9782,-76.49115,720,620),
        Featured("Eastport Waterfront","Annapolis, Maryland",38.9686,-76.4816,720,480)
    };
    public readonly List<Place> results=new();
    readonly Dictionary<string,List<Place>> cache=new(StringComparer.OrdinalIgnoreCase);
    [Serializable] sealed class CountyResult {public CountyFeature[] features;}
    [Serializable] sealed class CountyFeature {public Address attributes;public CountyPoint geometry;}
    [Serializable] sealed class Address {public string NUM_FULL,ST_FULL,CITY,ZIP_ADDR;}
    [Serializable] sealed class CountyPoint {public double x,y;}
    UnityWebRequest request,addressRequest;
    static readonly Regex CountyAddress=new Regex(@"^\s*(\d+[a-z]?)\s+([a-z0-9 .'-]+?\b(?:ct|court|st|street|rd|road|dr|drive|ln|lane|ave|avenue|cir|circle|pl|place|way|blvd|boulevard))\b[.,\s]+(Middletown|Frederick)\b(?:[.,\s]+(?:MD|Maryland)(?:\s+\d{5})?)?[.,\s]*$",RegexOptions.IgnoreCase);
    static readonly Dictionary<string,string> Suffixes=new(StringComparer.OrdinalIgnoreCase){
        {"court","CT"},{"street","ST"},{"road","RD"},{"drive","DR"},{"lane","LN"},{"avenue","AVE"},{"circle","CIR"},{"place","PL"},{"boulevard","BLVD"}};
    static readonly Dictionary<string,string> Directions=new(StringComparer.OrdinalIgnoreCase){
        {"north","N"},{"south","S"},{"east","E"},{"west","W"},
        {"northeast","NE"},{"northwest","NW"},{"southeast","SE"},{"southwest","SW"}};
    static readonly string[] UsStates=(
        "AL Alabama|AK Alaska|AZ Arizona|AR Arkansas|CA California|CO Colorado|CT Connecticut|DE Delaware|DC District of Columbia|FL Florida|"+
        "GA Georgia|HI Hawaii|ID Idaho|IL Illinois|IN Indiana|IA Iowa|KS Kansas|KY Kentucky|LA Louisiana|ME Maine|MD Maryland|"+
        "MA Massachusetts|MI Michigan|MN Minnesota|MS Mississippi|MO Missouri|MT Montana|NE Nebraska|NV Nevada|NH New Hampshire|"+
        "NJ New Jersey|NM New Mexico|NY New York|NC North Carolina|ND North Dakota|OH Ohio|OK Oklahoma|OR Oregon|"+
        "PA Pennsylvania|RI Rhode Island|SC South Carolina|SD South Dakota|TN Tennessee|TX Texas|UT Utah|VT Vermont|"+
        "VA Virginia|WA Washington|WV West Virginia|WI Wisconsin|WY Wyoming").Split('|');
    static string NormalizeAddress(string address){
        var words=Regex.Matches(address.ToUpperInvariant(),@"[\p{L}\p{Nd}]+");
        var normalized=new List<string>();
        foreach(Match word in words){
            string value=word.Value;
            if(normalized.Count==0&&char.IsDigit(value[0]))value=value.TrimStart('0');
            else if(Suffixes.TryGetValue(value,out var suffix))value=suffix;
            else if(Directions.TryGetValue(value,out var direction))value=direction;
            normalized.Add(value);
        }
        return string.Join(" ",normalized);
    }
    void RequestAddress(){
        var match=CountyAddress.Match(addressOnly?countyQuery:query);
        if(!match.Success)return;
        string street=Regex.Replace(match.Groups[2].Value.Trim(),@"\w+$",m=>Suffixes.TryGetValue(m.Value,out var shortName)?shortName:m.Value);
        if(addressOnly)street=Regex.Replace(street,@"^\w+|\w+$",m=>Directions.TryGetValue(m.Value,out var direction)?direction:m.Value);
        string where="NUM_FULL='"+match.Groups[1].Value.ToUpperInvariant()+"' AND UPPER(ST_FULL)='"+street.ToUpperInvariant().Replace("'","''")+"' AND UPPER(CITY)='"+match.Groups[3].Value.ToUpperInvariant()+"'";
        string url="https://fcgis.frederickcountymd.gov/server_pub/rest/services/Basemap/Addresses/MapServer/0/query?f=json&outFields=NUM_FULL%2CST_FULL%2CCITY%2CZIP_ADDR&outSR=4326&returnGeometry=true&where="+UnityWebRequest.EscapeURL(where);
        addressRequest=UnityWebRequest.Get(url);addressRequest.timeout=8;addressRequest.SendWebRequest();
    }
    void ReadAddress(){
        if(addressRequest==null||!addressRequest.isDone)return;
        try{
            if(addressRequest.result!=UnityWebRequest.Result.Success)return;
            var features=JsonUtility.FromJson<CountyResult>(addressRequest.downloadHandler.text)?.features;
            if(features==null||(!addressOnly&&features.Length!=1))return;
            var culture=System.Globalization.CultureInfo.InvariantCulture.TextInfo;
            for(int i=Math.Min(features.Length,5)-1;i>=0;i--){
                var row=features[i];
                if(row?.geometry==null||string.IsNullOrWhiteSpace(row.attributes?.ST_FULL)||
                    string.IsNullOrWhiteSpace(row.attributes.CITY)||string.IsNullOrWhiteSpace(row.attributes.NUM_FULL))continue;
                string street=culture.ToTitleCase(row.attributes.ST_FULL.ToLowerInvariant());
                string city=culture.ToTitleCase(row.attributes.CITY.ToLowerInvariant());
                var p=new Place{name=row.attributes.NUM_FULL+" "+street,number=row.attributes.NUM_FULL,street=street,
                    addressLocality=city,addressState="Maryland",addressCountry="United States",postcode=row.attributes.ZIP_ADDR,
                    region=city+", Maryland, US",lat=row.geometry.y,lon=row.geometry.x,
                    countryCode="US",kind="County address",width=1000,depth=1000};
                if(addressOnly){
                    if(!ExactAddress(p))continue;
                    results.RemoveAll(r=>SameAddressPoint(r,p));
                }else results.RemoveAll(r=>r.name.Equals(p.name,StringComparison.OrdinalIgnoreCase));
                results.Insert(0,p);
                if(results.Count>5)results.RemoveRange(5,results.Count-5);
            }
            if(!addressOnly&&results.Count>0){Status="";cache[query]=new List<Place>(results);}
        }catch(ArgumentException){/* Photon results remain available. */}
        finally{addressRequest.Dispose();addressRequest=null;}
    }
    string query="";
    bool addressOnly,searchFailed;
    string exactAddress,exactCity,countyQuery,cacheKey;
    string[] exactQualifiers;
    public string Status {get;private set;}
    public bool Busy=>pending||request!=null||addressRequest!=null;
    static string LocationText(string value)=>Regex.Replace(value?.Trim()??"", @"[\s.]+"," ").Trim();
    static bool SameLocationText(string a,string b)=>LocationText(a).Equals(LocationText(b),StringComparison.OrdinalIgnoreCase);
    bool ExactAddress(Place p){
        if(string.IsNullOrWhiteSpace(p.number)||string.IsNullOrWhiteSpace(p.street)||
            !SameLocationText(p.addressLocality,exactCity)||!(Math.Abs(p.lat)<=80&&Math.Abs(p.lon)<=180)||
            NormalizeAddress(p.number+" "+p.street)!=exactAddress)return false;
        foreach(string exact in exactQualifiers){
            if(SameLocationText(exact,p.postcode)||SameLocationText(exact,p.addressState)||
                SameLocationText(exact,p.addressCountry)||SameLocationText(exact,p.countryCode))continue;
            if(SameLocationText(p.countryCode,"US")&&(SameLocationText(exact,"USA")||
                Array.Exists(UsStates,s=>SameLocationText(s.Substring(0,2),exact)&&SameLocationText(s.Substring(3),p.addressState))))continue;
            return false;
        }
        return true;
    }
    static bool SameAddressPoint(Place a,Place b)=>
        string.Equals(a.addressLocality,b.addressLocality,StringComparison.OrdinalIgnoreCase)&&
        Math.Abs(a.lat-b.lat)<.000018&&Math.Abs(a.lon-b.lon)<.000022;
    float due,lastStart=-10;
    bool pending;
    public void Dispose(){
        if(request!=null){request.Abort();request.Dispose();request=null;}
        if(addressRequest!=null){addressRequest.Abort();addressRequest.Dispose();addressRequest=null;}
        pending=false;
    }
    public void Search(string input,bool exactBuildingAddress=false){
        Dispose();query=input.Trim();results.Clear();Status="";addressOnly=exactBuildingAddress;searchFailed=false;
        cacheKey=addressOnly?"address\n"+query:query;
        if(addressOnly){
            var parts=query.Split(',');
            if(parts.Length<2||!Regex.IsMatch(parts[0],@"^\d[\p{L}\p{Nd}/-]*\s+\S")||
                !Regex.IsMatch(parts[1],@"\p{L}")){
                Status="Enter the house number and street, then a comma and city.";
                return;
            }
            exactAddress=NormalizeAddress(parts[0]);
            exactCity=parts[1].Trim();
            countyQuery=parts[0]+", "+exactCity;
            var qualifiers=new List<string>();
            for(int i=2;i<parts.Length;i++){
                var tail=Regex.Match(parts[i].Trim(),@"^(.*?)\s+(\d{5}(?:-\d{4})?)$");
                if(tail.Success){qualifiers.Add(tail.Groups[1].Value);qualifiers.Add(tail.Groups[2].Value);}
                else if(!string.IsNullOrWhiteSpace(parts[i]))qualifiers.Add(parts[i]);
            }
            exactQualifiers=qualifiers.ToArray();
        }else foreach(var p in FeaturedPlaces)
            if(query.Length==0||p.Label.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0)results.Add(p);
        if(query.Length<3){if(query.Length>0)Status="Type at least three letters.";return;}
        if(cache.TryGetValue(cacheKey,out var saved)){results.Clear();results.AddRange(saved);return;}
        due=Mathf.Max(Time.realtimeSinceStartup+.60f,lastStart+1.05f);pending=true;
        Status="Searching places…";
    }
    public void Tick(){
        if(pending&&Time.realtimeSinceStartup>=due){
            pending=false;lastStart=Time.realtimeSinceStartup;
            string url="https://photon.komoot.io/api/?lang=en&limit=12&q="+UnityWebRequest.EscapeURL(query);
            request=UnityWebRequest.Get(url);request.timeout=8;request.SetRequestHeader("User-Agent","BoroughDrive/1.15 (OSM place search)");
            request.SendWebRequest();RequestAddress();
        }
        ReadAddress();
        if(request!=null&&request.isDone)ReadPhoton();
        if(addressOnly&&!Busy&&Status=="Searching places…"){
            Status=results.Count==0?(searchFailed?"Address search is unavailable. Try again.":"No exact address found. Check the number, street and city."):"";
            if(results.Count>0){if(cache.Count>=40)cache.Clear();cache[cacheKey]=new List<Place>(results);}
        }
    }
    void ReadPhoton(){
        try{
            if(request.result!=UnityWebRequest.Result.Success){
                if(addressOnly)searchFailed=true;
                else if(results.Count==0)Status="Place search is unavailable. Try a featured district or enter coordinates.";
                return;
            }
            var data=JsonUtility.FromJson<Response>(request.downloadHandler.text);
            foreach(var feature in data?.features??Array.Empty<Feature>()){
                var p=Parse(feature);if(p==null)continue;
                if(addressOnly){
                    if(!ExactAddress(p)||results.Exists(r=>SameAddressPoint(r,p)))continue;
                }else if(results.Exists(r=>string.Equals(r.name,p.name,StringComparison.OrdinalIgnoreCase)&&
                    Math.Abs(r.lat-p.lat)<.0015&&Math.Abs(r.lon-p.lon)<.0025))continue;
                if(addressOnly&&results.Count>=5)break;
                results.Add(p);
                if(results.Count>=5)break;
            }
            if(!addressOnly){
                Status=results.Count==0?"No matches. Add a city or street name.":"";
                if(results.Count>0&&addressRequest==null){if(cache.Count>=40)cache.Clear();cache[query]=new List<Place>(results);}
            }
        }catch(ArgumentException){if(addressOnly)searchFailed=true;else Status="Place search returned an unreadable result. Try again.";}
        finally{request.Dispose();request=null;}
    }
    static Place Parse(Feature f){
        var p=f?.properties;var xy=f?.geometry?.coordinates;
        if(p==null||xy==null||xy.Length!=2||!double.IsFinite(xy[0])||!double.IsFinite(xy[1]))return null;
        if(Math.Abs(xy[1])>80)return null;
        if(p.type=="country"||p.type=="state"||p.type=="county")return null;
        string name=string.IsNullOrWhiteSpace(p.name)?((p.housenumber??"")+" "+(p.street??"")).Trim():p.name;
        if(string.IsNullOrWhiteSpace(name))return null;
        var parts=new List<string>();
        string locality=string.IsNullOrWhiteSpace(p.city)?p.county:p.city;
        foreach(var s in new[]{locality,p.state,p.country??p.countrycode})
            if(!string.IsNullOrWhiteSpace(s)&&!parts.Contains(s)&&!s.Equals(name,StringComparison.OrdinalIgnoreCase))parts.Add(s);
        var place=new Place{name=name,countryCode=p.countrycode,region=string.Join(", ",parts),lat=xy[1],lon=xy[0],
            number=p.housenumber,street=p.street,addressLocality=locality,addressState=p.state,addressCountry=p.country,
            postcode=p.postcode,kind=(p.osm_value??p.type??"Place").Replace('_',' ')};
        bool town=p.type=="city"||p.osm_value=="town"||p.osm_value=="village";
        if(town||p.osm_value=="city")place.municipality=name;
        int minimum=town?900:p.type=="district"||p.type=="locality"?700:480;
        double sx=minimum,sz=minimum;
        if(p.extent?.Length==4){
            sx=Math.Abs(p.extent[2]-p.extent[0])*111320*Math.Cos(xy[1]*Math.PI/180);
            sz=Math.Abs(p.extent[1]-p.extent[3])*111070;
        }
        int Size(double m)=>Mathf.Clamp(Mathf.RoundToInt((float)(Math.Min(m,1800)*1.12+160)/20)*20,minimum,1500);
        place.width=Size(sx);place.depth=Size(sz);return place;
    }
}
