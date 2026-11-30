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
        public double lat, lon;
        public int width, depth;
        public string Label => name + " · " + region;
    }
    [Serializable] sealed class Response { public Feature[] features; }
    [Serializable] sealed class Feature { public Properties properties; public Geometry geometry; }
    [Serializable] sealed class Geometry { public double[] coordinates; }
    [Serializable] sealed class Properties {
        public string name,street,housenumber,city,district,county,state,country,countrycode,type,osm_value;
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
    [Serializable] sealed class Address {public string NUM_FULL,ST_FULL,CITY;}
    [Serializable] sealed class CountyPoint {public double x,y;}
    UnityWebRequest request,addressRequest;
    static readonly Regex CountyAddress=new Regex(@"^\s*(\d+[a-z]?)\s+([a-z0-9 .'-]+?\b(?:ct|court|st|street|rd|road|dr|drive|ln|lane|ave|avenue|cir|circle|pl|place|way|blvd|boulevard))\b[.,\s]+(Middletown|Frederick)\b(?:[.,\s]+(?:MD|Maryland)(?:\s+\d{5})?)?[.,\s]*$",RegexOptions.IgnoreCase);
    static readonly Dictionary<string,string> Suffixes=new(StringComparer.OrdinalIgnoreCase){
        {"court","CT"},{"street","ST"},{"road","RD"},{"drive","DR"},{"lane","LN"},{"avenue","AVE"},{"circle","CIR"},{"place","PL"},{"boulevard","BLVD"}};
    void RequestAddress(){
        var match=CountyAddress.Match(query);
        if(!match.Success)return;
        string street=Regex.Replace(match.Groups[2].Value.Trim(),@"\w+$",m=>Suffixes.TryGetValue(m.Value,out var shortName)?shortName:m.Value);
        string where="NUM_FULL='"+match.Groups[1].Value.ToUpperInvariant()+"' AND UPPER(ST_FULL)='"+street.ToUpperInvariant().Replace("'","''")+"' AND UPPER(CITY)='"+match.Groups[3].Value.ToUpperInvariant()+"'";
        string url="https://fcgis.frederickcountymd.gov/server_pub/rest/services/Basemap/Addresses/MapServer/0/query?f=json&outFields=NUM_FULL%2CST_FULL%2CCITY&outSR=4326&returnGeometry=true&where="+UnityWebRequest.EscapeURL(where);
        addressRequest=UnityWebRequest.Get(url);addressRequest.timeout=8;addressRequest.SendWebRequest();
    }
    void ReadAddress(){
        if(addressRequest==null||!addressRequest.isDone)return;
        try{
            if(addressRequest.result!=UnityWebRequest.Result.Success)return;
            var features=JsonUtility.FromJson<CountyResult>(addressRequest.downloadHandler.text)?.features;
            if(features?.Length!=1||features[0].geometry==null||features[0].attributes==null)return;
            var row=features[0];var culture=System.Globalization.CultureInfo.InvariantCulture.TextInfo;
            var p=new Place{name=row.attributes.NUM_FULL+" "+culture.ToTitleCase(row.attributes.ST_FULL.ToLowerInvariant()),
                region=culture.ToTitleCase(row.attributes.CITY.ToLowerInvariant())+", Maryland, US",lat=row.geometry.y,lon=row.geometry.x,
                kind="County address",width=1000,depth=1000};
            results.RemoveAll(r=>r.name.Equals(p.name,StringComparison.OrdinalIgnoreCase));results.Insert(0,p);
            if(results.Count>5)results.RemoveRange(5,results.Count-5);
            Status="";cache[query]=new List<Place>(results);
        }catch(ArgumentException){/* Photon results remain available. */}
        finally{addressRequest.Dispose();addressRequest=null;}
    }
    string query="";
    public string Status {get;private set;}
    float due,lastStart=-10;
    bool pending;
    public void Dispose(){
        if(request!=null){request.Abort();request.Dispose();request=null;}
        if(addressRequest!=null){addressRequest.Abort();addressRequest.Dispose();addressRequest=null;}
        pending=false;
    }
    public void Search(string input){
        Dispose();query=input.Trim();results.Clear();Status="";
        foreach(var p in FeaturedPlaces)
            if(query.Length==0||p.Label.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0)results.Add(p);
        if(query.Length<3){if(query.Length>0)Status="Type at least three letters.";return;}
        if(cache.TryGetValue(query,out var saved)){results.Clear();results.AddRange(saved);return;}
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
        if(request==null||!request.isDone)return;
        try{
            if(request.result!=UnityWebRequest.Result.Success){if(results.Count==0)Status="Place search is unavailable. Try a featured district or enter coordinates.";return;}
            var data=JsonUtility.FromJson<Response>(request.downloadHandler.text);
            foreach(var feature in data?.features??Array.Empty<Feature>()){
                var p=Parse(feature);if(p==null)continue;
                if(results.Exists(r=>string.Equals(r.name,p.name,StringComparison.OrdinalIgnoreCase)&&
                    Math.Abs(r.lat-p.lat)<.0015&&Math.Abs(r.lon-p.lon)<.0025))continue;
                results.Add(p);
                if(results.Count>=5)break;
            }
            Status=results.Count==0?"No matches. Add a city or street name.":"";
            if(results.Count>0&&addressRequest==null){if(cache.Count>=40)cache.Clear();cache[query]=new List<Place>(results);}
        }catch(ArgumentException){Status="Place search returned an unreadable result. Try again.";}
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
        var place=new Place{name=name,countryCode=p.countrycode,region=string.Join(", ",parts),lat=xy[1],lon=xy[0],kind=(p.osm_value??p.type??"Place").Replace('_',' ')};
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
