using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.InputSystem;

public sealed partial class DriveTitle
{
    const int PhotoPageSize=4;
    readonly AreaPlaceSearch photoPlaces=new();
    readonly RenderTexture[] photoPreviews=new RenderTexture[PhotoPageSize];
    Coroutine previewLoad;
    CancellationTokenSource photoLoadCancellation;
    Task<byte[]> photoReading;
    Task<(BuildingPhotoLinks.Link[] Links,string[] Files,bool Limited,BuildingPhotoLinks.RenderReport Report)> photoLoad;
    BuildingPhotoLinks.Link[] buildingLinks=Array.Empty<BuildingPhotoLinks.Link>();
    BuildingPhotoLinks.RenderReport photoReport;
    string[] photoFiles=Array.Empty<string>();
    string photoFile,photoQuery="",photoStatus="";
    AreaPlaceSearch.Place photoPlace;
    DriveLocation photoMap;
    int photoPage,photoSide;
    bool buildingPhotos,photoDirect,photoLimited,photoAddressFocused,photoBlurAddress,photoUsesSavedAddress,photoCornerView;
    bool photoFilenamePending,photoFilenameAddress;

    string PhotoScreen=>photoFile==null?"photo-list":photoPlace==null?"photo-address":"photo-confirm";
    int LastPhotoPage=>Math.Max(0,(photoFiles.Length-1)/PhotoPageSize);
    BuildingPhotoLinks.Link PhotoLink(string file)=>
        Array.Find(buildingLinks,l=>string.Equals(l.file,file,StringComparison.OrdinalIgnoreCase));

    void OpenBuildingPhotos(DriveLocation location,bool direct=false)
    {
        photoMap=location;photoDirect=direct;buildingPhotos=true;photoPage=0;photoStatus="";
        ReloadBuildingPhotos();
    }

    void ReloadBuildingPhotos()
    {
        if(photoLoad!=null)return;
        ReleasePhotoPreviews();
        photoFile=null;photoPlace=null;photoPlaces.Dispose();
        photoFiles=Array.Empty<string>();buildingLinks=Array.Empty<BuildingPhotoLinks.Link>();photoReport=null;
        photoLimited=false;photoStatus="";photoAddressFocused=photoBlurAddress=false;
        string folder=SurveyPhotoFolder,archive=photoMap?.area?.path;
        photoLoadCancellation=new CancellationTokenSource();
        var token=photoLoadCancellation.Token;
        photoLoad=Task.Run(()=>{
            var links=BuildingPhotoLinks.Load(folder);
            var inventory=BuildingPhotoLinks.Inventory(folder,links,token);
            BuildingPhotoLinks.RenderReport report=null;
            try{report=BuildingPhotoLinks.LastRender(archive);}
            catch(Exception e) when(e is IOException||e is InvalidDataException||e is UnauthorizedAccessException||e is ArgumentException){
                // A missing receipt does not prevent editing local links.
            }
            return (links,inventory.Files,inventory.Limited,report);
        },token);
    }

    void UpdateBuildingPhotos()
    {
        if(Keyboard.current?.escapeKey.wasPressedThisFrame==true){BackFromBuildingPhotos();return;}
        if(photoLoad?.IsCompleted==true){
            var load=photoLoad;photoLoad=null;
            photoLoadCancellation.Dispose();photoLoadCancellation=null;
            try{
                var (links,files,limited,report)=load.GetAwaiter().GetResult();
                buildingLinks=links;photoFiles=files;photoLimited=limited;photoReport=report;
                MovePhotoPage(0);
            }catch(Exception e){photoStatus="Could not read the photo folder. "+e.Message;}
        }
        if(photoFile!=null&&photoPlace==null){
            photoPlaces.Tick();
            if(photoFilenamePending&&!photoPlaces.Busy&&!photoAddressFocused){
                photoFilenamePending=false;
                var suggested=FilenamePlace();
                if(suggested!=null){
                    photoPlace=suggested;
                    photoBlurAddress=true;
                }
            }
        }
    }

    AreaPlaceSearch.Place FilenamePlace()
    {
        if(photoPlaces.results.Count==1)return photoPlaces.results[0];
        var county=photoPlaces.results.Where(p=>p.kind=="County address").ToArray();
        if(county.Length!=1)return null;
        var exact=county[0];
        // One surveyed address pin can represent the same address as a nearby
        // place point at its entrance. Keep more distant choices visible.
        return photoPlaces.results.All(p=>
            string.Equals(p.addressLocality,exact.addressLocality,StringComparison.OrdinalIgnoreCase)&&
            string.Equals(p.addressState,exact.addressState,StringComparison.OrdinalIgnoreCase)&&
            Math.Abs(p.lat-exact.lat)<.00018&&Math.Abs(p.lon-exact.lon)<.00023)?exact:null;
    }

    void ReleasePhotoPreviews()
    {
        if(previewLoad!=null){StopCoroutine(previewLoad);previewLoad=null;}
        for(int i=0;i<photoPreviews.Length;i++){
            if(photoPreviews[i]){photoPreviews[i].Release();Destroy(photoPreviews[i]);}
            photoPreviews[i]=null;
        }
    }

    void CloseBuildingPhotos()
    {
        photoLoadCancellation?.Cancel();photoLoadCancellation?.Dispose();photoLoadCancellation=null;
        buildingPhotos=false;photoLoad=null;photoPlaces.Dispose();ReleasePhotoPreviews();
        if(photoReading?.IsCompleted==true)photoReading=null;
        photoAddressFocused=photoBlurAddress=false;
        photoFile=null;photoPlace=null;photoMap=null;photoReport=null;
        buildingLinks=Array.Empty<BuildingPhotoLinks.Link>();photoFiles=Array.Empty<string>();
    }

    void BackFromBuildingPhotos()
    {
        if(photoPlace!=null&&!photoUsesSavedAddress){
            photoPlace=null;photoFilenamePending=false;photoStatus="";photoPlaces.Search(photoQuery,true);return;
        }
        if(photoFile!=null){photoFile=null;photoPlaces.Dispose();photoStatus="";return;}
        bool direct=photoDirect;
        CloseBuildingPhotos();
        if(direct)BackFromBuilder();
    }

    void MovePhotoPage(int delta)
    {
        photoPage=Mathf.Clamp(photoPage+delta,0,LastPhotoPage);
        ReleasePhotoPreviews();
        if(photoFiles.Length>0)previewLoad=StartCoroutine(LoadPhotoPreviews(SurveyPhotoFolder,photoPage*PhotoPageSize));
    }

    IEnumerator LoadPhotoPreviews(string folder,int start)
    {
        for(int i=0;i<PhotoPageSize&&start+i<photoFiles.Length;i++){
            string file=photoFiles[start+i];
            while(photoReading!=null&&!photoReading.IsCompleted)yield return null;
            var reading=photoReading=Task.Run(()=>BuildingPhotoLinks.PreviewBytes(folder,file));
            while(!reading.IsCompleted)yield return null;
            photoReading=null;
            if(reading.Status!=TaskStatus.RanToCompletion||reading.Result==null)continue;
            var source=new Texture2D(2,2,TextureFormat.RGBA32,false);
            try{
                if(!source.LoadImage(reading.Result,true))continue;
                float scale=Mathf.Min(1,240f/Mathf.Max(source.width,source.height));
                var preview=new RenderTexture(Mathf.Max(1,Mathf.RoundToInt(source.width*scale)),
                    Mathf.Max(1,Mathf.RoundToInt(source.height*scale)),0){name="Building photo preview"};
                Graphics.Blit(source,preview);
                photoPreviews[i]=preview;
            }finally{Destroy(source);}
            yield return null;
        }
        previewLoad=null;
    }

    void OpenPhotoFolder()
    {
        try{
            string folder=Directory.CreateDirectory(SurveyPhotoFolder).FullName;
            Process.Start(new ProcessStartInfo(folder){UseShellExecute=true});
        }catch(Exception e){photoStatus=e.Message;}
    }

    void EditBuildingPhoto(string file)
    {
        photoFile=file;photoPlace=null;photoStatus="";photoAddressFocused=false;
        var link=PhotoLink(file);
        photoSide=Math.Max(0,Array.FindIndex(BuildingPhotoLinks.Sides,s=>s.Equals(link?.side,StringComparison.OrdinalIgnoreCase)));
        photoCornerView=link?.cornerView==true;
        photoQuery=link==null?"":link.Address+", "+link.region;
        photoUsesSavedAddress=link!=null;
        photoFilenamePending=photoFilenameAddress=false;
        if(link!=null)UseLinkedPhotoAddress(link);
        else{
            string context=photoMap?.region;
            if(string.IsNullOrWhiteSpace(context))context=regionName;
            if(string.IsNullOrWhiteSpace(context)&&buildingLinks.Length>0&&
                buildingLinks.All(l=>string.Equals(l.region,buildingLinks[0].region,StringComparison.OrdinalIgnoreCase)))
                context=buildingLinks[0].region;
            var (query,side,corner)=BuildingPhotoLinks.AddressFromFileName(file,context);
            photoQuery=LimitName(query,110);photoSide=side;photoCornerView=corner;
            photoFilenameAddress=photoQuery.Length>0;
            photoFilenamePending=photoFilenameAddress&&photoQuery.Contains(",");
            photoPlaces.Search(photoQuery,true);
        }
        GUI.FocusControl(null);
    }

    void UseLinkedPhotoAddress(BuildingPhotoLinks.Link link)
    {
        photoPlaces.Dispose();
        photoFilenamePending=false;photoFilenameAddress=false;
        photoPlace=new AreaPlaceSearch.Place{number=link.number,street=link.street,region=link.region,
            lat=link.latitude,lon=link.longitude};
        photoAddressFocused=false;photoStatus="";
        GUI.FocusControl(null);
    }

    void ChangePhotoAddress()
    {
        photoPlace=null;photoUsesSavedAddress=false;photoStatus="";
        photoPlaces.Search(photoQuery,true);
    }

    void ApplyPhotoLink(bool unlink)
    {
        try{
            var existing=PhotoLink(photoFile);
            var link=unlink?null:new BuildingPhotoLinks.Link{
                id=Guid.NewGuid().ToString("N"),file=photoFile,number=photoPlace.number,street=photoPlace.street,
                region=photoPlace.region,latitude=photoPlace.lat,longitude=photoPlace.lon,
                side=BuildingPhotoLinks.Sides[photoSide].ToLowerInvariant(),cornerView=photoCornerView};
            bool unchanged=link!=null&&existing!=null&&link.side==existing.side&&link.number==existing.number&&
                link.street==existing.street&&link.region==existing.region&&link.latitude==existing.latitude&&
                link.longitude==existing.longitude&&link.cornerView==existing.cornerView;
            if(!unchanged)buildingLinks=BuildingPhotoLinks.Save(SurveyPhotoFolder,photoFile,link,existing?.id);
            photoStatus=unlink?"Link removed. The photo is still in the folder.":
                unchanged?"Link kept for "+link.Address+".":"Linked to "+link.Address+". Create or rerender an area that includes this address.";
            photoFile=null;photoPlace=null;photoPlaces.Dispose();
        }catch(Exception e){photoStatus=e.Message;}
    }

    string PhotoOutcome(BuildingPhotoLinks.Link link)
    {
        if(link==null)return "Unlinked";
        string status=photoReport?.photos?.FirstOrDefault(p=>p?.id==link.id)?.status;
        return status switch{
            "inferred"=>"Used on last render · inferred details",
            "corroborated"=>"Used on last render · supported inferred details",
            "duplicate"=>"Last render · duplicate skipped",
            "duplicate-conflict"=>"Last render · same photo assigned to different faces",
            "conflicting-views"=>"Last render · views disagreed",
            "needs-straight-view"=>"Last render · needs a straight-on photo of this face",
            "address-unresolved"=>"Last render · exact building unresolved",
            "front-unresolved"=>"Last render · frontage unresolved",
            "front-withheld"=>"Last render · existing façade kept",
            "alternate"=>"Last render · another photo used for this face",
            "image-unreadable"=>"Last render · image unreadable",
            "budget"=>"Last render · photo work limit reached",
            "outside-detailed-core"=>"Last render · outside the detailed map core",
            "evidence-withheld"=>"Last render · insufficient visual evidence",
            _=>photoReport==null?"Linked · ready for rendering":"Linked · no use recorded on last render"
        };
    }

    void DrawBuildingPhotos(float x,float y)
    {
        Label(new Rect(x,y+8,610,52),"BUILDING PHOTOS",45,Cream,true);
        if(photoFile==null)DrawPhotoInventory(x,y);
        else DrawPhotoAddress(x,y);
        if(!string.IsNullOrEmpty(photoStatus))GUI.Label(new Rect(x,y+451,611,53),photoStatus,bodyStyle);
        if(FormButton(new Rect(x+428,y+515,183,45),photoDirect&&photoFile==null?"Back to World":"Back",buttonStyle))
            BackFromBuildingPhotos();
    }

    void DrawPhotoInventory(float x,float y)
    {
        GUI.Label(new Rect(x,y+58,611,30),"Add JPG or PNG photos. Link each angle to the face it shows.",bodyStyle);
        if(FormButton(new Rect(x,y+97,211,39),"Open Survey Photos",buttonStyle))OpenPhotoFolder();
        GUI.enabled=photoLoad==null;
        if(FormButton(new Rect(x+224,y+97,122,39),"Refresh",buttonStyle))ReloadBuildingPhotos();
        GUI.enabled=true;
        if(photoLoad!=null){
            Label(new Rect(x,y+154,609,47),"Reading Survey Photos…",20,GlassPanel.Seafoam);
            return;
        }
        if(photoFiles.Length==0)GUI.Label(new Rect(x,y+154,611,64),
            "Drop photos into Survey Photos and select Refresh.",bodyStyle);
        else{
            int start=photoPage*PhotoPageSize;
            for(int i=0;i<PhotoPageSize&&start+i<photoFiles.Length;i++){
                string file=photoFiles[start+i];
                var link=PhotoLink(file);
                var row=new Rect(x,y+154+i*64,611,59);
                GlassPanel.Round(row,new Color(.18f,.35f,.45f,.44f),9);
                if(photoPreviews[i])GUI.DrawTexture(new Rect(x+4,row.y+3,92,53),photoPreviews[i],ScaleMode.ScaleToFit);
                else Label(new Rect(x+10,row.y+4,86,51),previewLoad!=null?"Loading…":"No preview",13,GlassPanel.Seafoam);
                Label(new Rect(x+106,row.y+2,492,22),LimitName(file,65),18,Cream,true);
                if(link!=null){
                    string faceName=char.ToUpperInvariant(link.side[0])+link.side.Substring(1);
                    Label(new Rect(x+106,row.y+25,492,17),LimitName(link.Address+" · "+faceName+(link.cornerView?" · Corner view":""),67),14,Cream);
                }
                Label(new Rect(x+106,row.y+(link==null?28:41),492,17),PhotoOutcome(link),14,GlassPanel.Seafoam);
                if(FormButton(row,GUIContent.none,GUIStyle.none)){EditBuildingPhoto(file);return;}
            }
            if(LastPhotoPage>0){
                GUI.enabled=photoPage>0;
                if(FormButton(new Rect(x,y+417,68,34),"‹",buttonStyle))MovePhotoPage(-1);
                GUI.enabled=photoPage<LastPhotoPage;
                if(FormButton(new Rect(x+80,y+417,68,34),"›",buttonStyle))MovePhotoPage(1);
                GUI.enabled=true;
            }
            float offset=LastPhotoPage>0?159:0;
            string page=LastPhotoPage>0?$"{photoPage+1} / {LastPhotoPage+1}   ·   ":"";
            Label(new Rect(x+offset,y+417,611-offset,34),page+$"{buildingLinks.Length} linked"+
                (photoLimited?"   ·   Folder scan limit reached":""),16,Cream);
        }
        string summary=photoMap==null?"Links apply to new or saved areas that cover the address.":
            photoReport==null?"Last render · "+photoMap.name+" · no photo report":
            !string.IsNullOrWhiteSpace(photoReport.problem)?"Last render could not read building photo links.":
            $"Last render · {photoMap.name}";
        Label(new Rect(x,y+515,410,22),LimitName(summary,59),14,GlassPanel.Seafoam);
        if(photoReport!=null&&string.IsNullOrWhiteSpace(photoReport.problem)){
            string walls=photoReport.inferredWalls switch {0=>"",1=>" on 1 wall",_=>$" on {photoReport.inferredWalls} walls"};
            string duplicates=photoReport.duplicates>0?$" · {photoReport.duplicates} duplicates":"";
            Label(new Rect(x,y+537,421,22),$"{photoReport.used} photos used{walls} · {photoReport.unresolved} unresolved"+duplicates,14,GlassPanel.Seafoam);
        }
    }

    void DrawPhotoAddress(float x,float y)
    {
        var existing=PhotoLink(photoFile);
        int preview=Array.IndexOf(photoFiles,photoFile)-photoPage*PhotoPageSize;
        if(preview>=0&&preview<PhotoPageSize&&photoPreviews[preview])
            GUI.DrawTexture(new Rect(x,y+67,134,82),photoPreviews[preview],ScaleMode.ScaleToFit);
        Label(new Rect(x+145,y+66,466,33),LimitName(photoFile,59),20,Cream,true);
        string guidance=photoFilenameAddress?"Address from filename · review before linking.":
            "Choose the building shown in this photo.";
        Label(new Rect(x+145,y+101,466,27),existing==null?guidance:LimitName(existing.Address+" · "+PhotoOutcome(existing),72),16,GlassPanel.Seafoam);
        if(photoPlace!=null){
            Label(new Rect(x,y+153,611,40),LimitName(photoPlace.number+" "+photoPlace.street,69),29,Cream,true);
            Label(new Rect(x,y+193,611,27),LimitName(photoPlace.region,92),17,GlassPanel.Seafoam);
            Label(new Rect(x,y+233,611,35),"Which face of the building is shown?",20,Cream);
            for(int i=0;i<BuildingPhotoLinks.Sides.Length;i++){
                var row=new Rect(x+i*123,y+277,119,42);
                if(i==photoSide)GlassPanel.Round(row,new Color(.22f,.49f,.62f,.64f),8);
                if(FormButton(row,BuildingPhotoLinks.Sides[i],buttonStyle))photoSide=i;
            }
            if(FormButton(new Rect(x,y+342,187,41),photoCornerView?"Corner view  ·  On":"Corner view  ·  Off",buttonStyle))
                photoCornerView=!photoCornerView;
            GUI.Label(new Rect(x+201,y+326,410,74),photoCornerView?
                "Choose the face to check. A corner photo can support a straight-on photo of that face.":
                "Front means the address street. Choose a compass direction for another wall.",bodyStyle);
            if(existing!=null&&FormButton(new Rect(x,y+409,201,37),"Change address",buttonStyle)){ChangePhotoAddress();return;}
            if(FormButton(new Rect(x,y+515,201,45),existing==null?"Confirm link":"Save link",buttonStyle)){ApplyPhotoLink(false);return;}
            if(existing!=null&&FormButton(new Rect(x+215,y+515,198,45),"Unlink photo",buttonStyle))ApplyPhotoLink(true);
            return;
        }
        const string control="Building photo address";
        var input=new Rect(x,y+155,611,43);
        GlassPanel.Round(input,new Color(.44f,.67f,.80f,.19f),9);
        if(photoBlurAddress){GUI.FocusControl(null);photoBlurAddress=false;}
        if(Event.current.type==EventType.KeyDown&&Event.current.keyCode==KeyCode.Return&&GUI.GetNameOfFocusedControl()==control){
            GUI.FocusControl(null);photoAddressFocused=false;keyboardActivityFocus=true;
            formFocus=photoPlaces.results.Count>0?1:0;Event.current.Use();
        }
        GUI.SetNextControlName(control);
        string query=FormField(input,control,photoQuery,110,fieldStyle,nativeKeyboard:true);
        photoAddressFocused=GUI.GetNameOfFocusedControl()==control;
        if(query!=photoQuery){
            photoQuery=query;photoFilenamePending=photoFilenameAddress=false;photoPlaces.Search(query,true);photoStatus="";
        }
        if(photoQuery.Length==0&&!photoAddressFocused)
            Label(new Rect(x+11,y+155,598,43),"Number and street, city",18,GlassPanel.Seafoam);
        string hint=photoPlaces.Busy?"Searching exact addresses…":photoPlaces.results.Count>1?
            "Multiple matches. Check the location or add a state or postal code.":
            photoPlaces.results.Count==1?"Select this address to confirm the building.":photoPlaces.Status;
        if(photoFilenameAddress&&!photoQuery.Contains(","))hint="Address from filename. Add a comma and city to check it.";
        if(!string.IsNullOrEmpty(hint))Label(new Rect(x,y+202,611,30),hint,16,GlassPanel.Seafoam);
        if(!photoPlaces.Busy)
            for(int i=0;i<photoPlaces.results.Count;i++){
                var place=photoPlaces.results[i];
                var row=new Rect(x,y+235+i*42,611,39);
                GlassPanel.Round(row,new Color(.18f,.35f,.45f,.44f),7);
                Label(new Rect(x+10,row.y,416,row.height),LimitName(place.number+" "+place.street+" · "+place.region,62),17,Cream);
                if(photoPlaces.results.Count>1)
                    Label(new Rect(x+435,row.y,170,row.height),FormattableString.Invariant($"{place.lat:F5}, {place.lon:F5}"),13,GlassPanel.Seafoam);
                if(FormButton(row,GUIContent.none,GUIStyle.none)){
                    photoPlace=place;photoStatus="";photoAddressFocused=false;GUI.FocusControl(null);return;
                }
            }
        if(existing!=null&&FormButton(new Rect(x,y+515,198,45),"Unlink photo",buttonStyle))ApplyPhotoLink(true);
        if(existing==null&&buildingLinks.LastOrDefault() is BuildingPhotoLinks.Link recent&&
            FormButton(new Rect(x,y+515,410,45),"Use recent address · "+LimitName(recent.Address,38),buttonStyle))
            UseLinkedPhotoAddress(recent);
    }

    bool NavigatePhotoKeyboard(Keyboard keys)
    {
        if(keys==null)return false;
        bool tab=keys.tabKey.wasPressedThisFrame;
        if(photoAddressFocused&&!tab)return false;
        int move=tab?(keys.shiftKey.isPressed?-1:1):
            (keys.downArrowKey.wasPressedThisFrame||keys.rightArrowKey.wasPressedThisFrame?1:0)
            -(keys.upArrowKey.wasPressedThisFrame||keys.leftArrowKey.wasPressedThisFrame?1:0);
        bool activate=keys.enterKey.wasPressedThisFrame||keys.spaceKey.wasPressedThisFrame;
        if(move==0&&!activate)return false;
        photoBlurAddress=photoAddressFocused&&tab;
        keyboardActivityFocus=true;
        if(formCount>0&&move!=0)formFocus=(formFocus+move+formCount)%formCount;
        if(activate)pressForm=true;
        return true;
    }
}

