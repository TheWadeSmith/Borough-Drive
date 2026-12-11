using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;

public sealed partial class DriveTitle
{
    readonly List<DriveLocation> savedAreas=new();
    int savedRevision;
    void OpenLibrary(){
        buildProgress=null;
        places.Dispose();showMatches=false;finishedPath=null;editing=null;
        library=true;confirmDelete=false;feedback="";
        RefreshSavedAreas(overlayHud?session.Location:LocationCatalog.All[mapId]);
    }
    void RefreshSavedAreas(DriveLocation selectedArea){
        savedAreas.Clear();
        foreach(var location in LocationCatalog.All)if(location.area!=null)savedAreas.Add(location);
        savedIndex=selectedArea==null?0:Math.Max(0,savedAreas.FindIndex(area=>area.id==selectedArea.id));
        savedRevision=LocationCatalog.Revision;
    }
    void BrowseSaved(int step){
        if(savedAreas.Count==0)return;
        savedIndex=(savedIndex+step+savedAreas.Count)%savedAreas.Count;confirmDelete=false;feedback="";
    }
    void EditSaved(){
        if(savedAreas.Count==0)return;
        try{
            var location=savedAreas[savedIndex];
            if(LocationCatalog.IsUserArea(location))session.CheckSavedAreaMutation(location);
            using var zip=ZipFile.OpenRead(location.area.path);
            string json=Encoding.UTF8.GetString(GeneratedArea.Read(zip,"Sources/location.json",16384));
            FillAreaForm(json);
            editing=LocationCatalog.IsUserArea(location)?location:null;
            library=false;confirmDelete=false;feedback="";
        }catch(Exception error){feedback="Could not read generation settings · "+error.Message;}
    }
    void DeleteSaved(){
        if(savedAreas.Count==0||!LocationCatalog.IsUserArea(savedAreas[savedIndex]))return;
        if(!confirmDelete){confirmDelete=true;feedback="Delete this saved area from this PC?";return;}
        try{
            var location=savedAreas[savedIndex];
            var selectedMap=LocationCatalog.All[mapId];
            session.DeleteSavedArea(location);
            mapId=0;
            for(int i=0;i<LocationCatalog.All.Count;i++)if(LocationCatalog.All[i]==selectedMap)mapId=(byte)i;
            if(!overlayHud)SetPhotograph();savedAreas.RemoveAt(savedIndex);savedRevision=LocationCatalog.Revision;
            savedIndex=Math.Max(0,Math.Min(savedIndex,savedAreas.Count-1));
            confirmDelete=false;feedback="Deleted "+location.name+".";
        }catch(Exception error){feedback=error.Message;}
    }
    void UpdateLibrary(){
        if(savedRevision!=LocationCatalog.Revision)
            RefreshSavedAreas(savedAreas.Count>0?savedAreas[savedIndex]:null);
        var key=Keyboard.current;
        if(key?.escapeKey.wasPressedThisFrame==true){
            if(confirmDelete){confirmDelete=false;feedback="";}else OpenBuilder();
            return;
        }
        if(key?.leftArrowKey.wasPressedThisFrame==true)BrowseSaved(-1);
        if(key?.rightArrowKey.wasPressedThisFrame==true)BrowseSaved(1);
        if(key?.deleteKey.wasPressedThisFrame==true)DeleteSaved();
        if(key?.enterKey.wasPressedThisFrame==true){
            if(confirmDelete)DeleteSaved();else EditSaved();
        }
    }
    void DrawLibrary(float x,float y){
        Card(new Rect(x-22,y-10,668,600));
        Label(new Rect(x,y+8,610,52),"SAVED AREAS",45,Cream,true);
        if(savedAreas.Count>0){
            var loc=savedAreas[savedIndex];
            Label(new Rect(x,y+87,610,30),loc.region,19,GlassPanel.Seafoam);
            Label(new Rect(x,y+124,609,58),loc.name,33,Cream,true);
            bool owned=LocationCatalog.IsUserArea(loc);
            GUI.Label(new Rect(x,y+183,610,50),owned?"Rerender with the saved settings or adjust the area first.":"A copy of this included district can be generated with your own settings.",bodyStyle);
            if(!string.IsNullOrEmpty(loc.regionalClimateSummary))
                Label(new Rect(x,y+233,610,27),loc.regionalClimateSummary,16,GlassPanel.Seafoam);
            if(loc.surveyCoverage!=null&&loc.surveyCoverage.buildings>0)
                Label(new Rect(x,y+260,610,27),loc.surveyCoverage.Summary,17,GlassPanel.Seafoam);
            if(FormButton(new Rect(x,y+296,85,40),"‹",buttonStyle))BrowseSaved(-1);
            Label(new Rect(x+112,y+296,141,40),$"{savedIndex+1} / {savedAreas.Count}",20,Cream);
            if(FormButton(new Rect(x+195,y+296,85,40),"›",buttonStyle))BrowseSaved(1);
            if(FormButton(new Rect(x,y+390,270,52),confirmDelete?"Keep area":owned?"Rerender…":"Generate a copy…",buttonStyle)){
                if(confirmDelete){confirmDelete=false;feedback="";}else EditSaved();
            }
            if(!confirmDelete&&FormButton(new Rect(x+302,y+296,193,40),"Drive here",buttonStyle)){
                OpenBuiltArea(loc);
            }
            if(!confirmDelete&&FormButton(new Rect(x,y+344,280,37),BoroughPad.Active?"Building Photos":"Building Photos  F6",buttonStyle))
                OpenBuildingPhotos(loc);
            if(owned&&FormButton(new Rect(x+290,y+390,205,52),confirmDelete?"Confirm delete":"Delete…",buttonStyle))DeleteSaved();
        }else Label(new Rect(x,y+132,609,58),"Your generated locations appear here.",23,Cream);
        GUI.Label(new Rect(x,y+451,611,48),feedback,bodyStyle);
        if(FormButton(new Rect(x,y+515,195,46),"Create area",buttonStyle))OpenBuilder();
        if(FormButton(new Rect(x+215,y+515,185,46),"Open folder",buttonStyle))OpenAreaFolder();
        if(overlayHud&&FormButton(new Rect(x+422,y+515,189,46),"Back to World",buttonStyle))BackFromBuilder();
    }
}
