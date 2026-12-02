using System;
using System.Diagnostics;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

public sealed partial class DriveTitle
{
    Process previewProcess;
    Texture2D boundaryMap;
    string previewDirectory,previewError;
    bool reviewing;
    [Serializable] sealed class OutlinePreview {
        public float scale,centerX,centerZ,minX,maxX,minZ,maxZ;
        public Vector2[] points,defaults;
    }
    OutlinePreview previewOutline;
    Vector2[] areaOutline,workingOutline,editedOutline;
    bool outlineEdited;
    int draggedPoint=-1,padPoint;
    bool padEditingOutline;
    internal bool BoundaryReady=>reviewing&&boundaryMap;
    void StartPreview(Request request){
        ClearPreview();
        reviewing=true;
        try{
            previewDirectory=Directory.CreateDirectory(Path.Combine(Application.temporaryCachePath,"Area preview",Guid.NewGuid().ToString("N"))).FullName;
            string config=Path.Combine(previewDirectory,"request.json");
            File.WriteAllText(config,JsonUtility.ToJson(request));
            string tools=ToolFolder();
            var start=new ProcessStartInfo(Path.Combine(tools,"Runtime","python.exe"),
                "-B -X utf8 \""+Path.Combine(tools,"MapSource","area_preview.py")+"\" \""+config+"\""){
                WorkingDirectory=tools,UseShellExecute=false,CreateNoWindow=true};
            AreaSourceCache.Configure(start,CacheRoot,ReuseSources,LocationCatalog.UserFolder,LocationCatalog.Folder);
            previewProcess=Process.Start(start);
        }catch(Exception e){previewError=e.Message;}
    }
    void ClearPreview(){
        if(previewProcess!=null){
            try{if(!previewProcess.HasExited){previewProcess.Kill();previewProcess.WaitForExit(1500);}}
            catch(InvalidOperationException){}
            previewProcess.Dispose();previewProcess=null;
        }
        if(boundaryMap)Destroy(boundaryMap);
        boundaryMap=null;reviewing=false;previewError=null;
        previewOutline=null;workingOutline=null;editedOutline=null;outlineEdited=false;draggedPoint=-1;padPoint=0;padEditingOutline=false;
        if(previewDirectory==null)return;
        try{Directory.Delete(previewDirectory,true);}catch(IOException e){UnityEngine.Debug.LogWarning(e.Message);}
        previewDirectory=null;
    }
    void UpdatePreview(){
        if(previewProcess!=null&&previewProcess.HasExited){
            try{
                if(previewProcess.ExitCode!=0){
                    var detail=Path.Combine(previewDirectory,"preview-error.txt");
                    previewError=File.Exists(detail)?File.ReadAllText(detail):"Map service unavailable.";
                }else{
                    var image=new Texture2D(2,2,TextureFormat.RGB24,false);
                    if(image.LoadImage(File.ReadAllBytes(Path.Combine(previewDirectory,"preview.png")))){
                        boundaryMap=image;
                        var metadata=Path.Combine(previewDirectory,"preview-boundary.json");
                        if(File.Exists(metadata)){
                            previewOutline=JsonUtility.FromJson<OutlinePreview>(File.ReadAllText(metadata));
                            workingOutline=previewOutline?.points;
                        }
                    }
                    else{Destroy(image);previewError="The map image could not be read.";}
                }
            }catch(Exception e){previewError=e.Message;}
            previewProcess.Dispose();previewProcess=null;
        }
        var k=Keyboard.current;var pad=Gamepad.current;
        if(k?.escapeKey.wasPressedThisFrame==true){ClearPreview();return;}
        if(BoundaryReady&&(k?.enterKey.wasPressedThisFrame==true))Generate();
    }
    void DrawOutline(Rect image)
    {
        if(previewOutline==null||workingOutline==null||workingOutline.Length<3)return;
        var data=previewOutline;
        float factor=image.width/780;
        Vector2 ToScreen(Vector2 point)=>new(image.center.x+(point.x-data.centerX)*data.scale*factor,
            image.center.y-(point.y-data.centerZ)*data.scale*factor);
        var input=Event.current;
        if(HandleOutlineInput(image,input.type,input.button,input.mousePosition))input.Use();
        if(input.type!=EventType.Repaint)return;
        var previous=GUI.color;
        for(int i=0;i<workingOutline.Length;i++){
            var a=ToScreen(workingOutline[i]);var b=ToScreen(workingOutline[(i+1)%workingOutline.Length]);
            var direction=b-a;var matrix=GUI.matrix;
            GUIUtility.RotateAroundPivot(Mathf.Atan2(direction.y,direction.x)*Mathf.Rad2Deg,a);
            GUI.color=new Color(.32f,.92f,.82f);
            GUI.DrawTexture(new Rect(a.x,a.y-1,direction.magnitude,2),Texture2D.whiteTexture);
            GUI.matrix=matrix;
            GUI.color=draggedPoint==i||padEditingOutline&&padPoint==i?GlassPanel.Gold:Cream;
            GUI.DrawTexture(new Rect(a.x-3,a.y-3,6,6),Texture2D.whiteTexture);
        }
        GUI.color=previous;
    }

    bool HandleOutlineInput(Rect image,EventType type,int button,Vector2 mouse)
    {
        var data=previewOutline;
        float factor=image.width/780;
        Vector2 ToScreen(Vector2 point)=>new(image.center.x+(point.x-data.centerX)*data.scale*factor,
            image.center.y-(point.y-data.centerZ)*data.scale*factor);
        if(type==EventType.MouseDown&&button==0&&image.Contains(mouse)){
            float best=100;
            for(int i=0;i<workingOutline.Length;i++){
                float distance=(ToScreen(workingOutline[i])-mouse).sqrMagnitude;
                if(distance<best){best=distance;draggedPoint=i;}
            }
            if(draggedPoint<0&&workingOutline.Length<128){
                best=49;int edge=-1;float fraction=0;
                for(int i=0;i<workingOutline.Length;i++){
                    var a=ToScreen(workingOutline[i]);
                    var delta=ToScreen(workingOutline[(i+1)%workingOutline.Length])-a;
                    float t=Mathf.Clamp01(Vector2.Dot(mouse-a,delta)/Mathf.Max(1,delta.sqrMagnitude));
                    float distance=(a+delta*t-mouse).sqrMagnitude;
                    if(distance<best&&t>.01f&&t<.99f){edge=i;best=distance;fraction=t;}
                }
                if(edge>=0){
                    var split=Vector2.Lerp(workingOutline[edge],workingOutline[(edge+1)%workingOutline.Length],fraction);
                    var vertices=new System.Collections.Generic.List<Vector2>(workingOutline);
                    draggedPoint=edge+1;vertices.Insert(draggedPoint,split);workingOutline=vertices.ToArray();
                }
            }
            return draggedPoint>=0;
        }else if(type==EventType.MouseDrag&&draggedPoint>=0){
            var delta=(mouse-image.center)/(data.scale*factor);
            Vector2 position=new(data.centerX+delta.x,data.centerZ-delta.y);
            MoveOutlinePoint(draggedPoint,position);
            return true;
        }else if(type==EventType.MouseUp&&draggedPoint>=0){
            draggedPoint=-1;return true;
        }
        return false;
    }

    void MoveOutlinePoint(int index,Vector2 position){
        var data=previewOutline;
        position=new Vector2(Mathf.Clamp(position.x,data.minX,data.maxX),Mathf.Clamp(position.y,data.minZ,data.maxZ));
        var saved=workingOutline[index];
        workingOutline[index]=position;
        if(ValidOutline(workingOutline)&&(saved-position).sqrMagnitude>.0001f){
            editedOutline=workingOutline;outlineEdited=true;
        }else workingOutline[index]=saved;
    }

    void ResetReviewOutline(){
        workingOutline=(Vector2[])previewOutline.defaults.Clone();editedOutline=null;outlineEdited=true;padPoint=0;
    }

    bool NavigateOutline(Gamepad pad){
        if(!reviewing||previewOutline==null||workingOutline==null)return false;
        var step=BoroughPad.Step;
        int direction=step.x!=0?step.x:-step.y;
        if(!padEditingOutline){
            // Keep the shared focus styling, but handle boundary actions even
            // when the menu has not repainted since the last pad event.
            if(direction!=0)formFocus=(formFocus+4+direction)%4;
            if(BoroughPad.Back){ClearPreview();BoroughPad.Consume();return true;}
            if(BoroughPad.Confirm){
                switch(formFocus){
                    case 0: padEditingOutline=true;break;
                    case 1: ResetReviewOutline();break;
                    case 2: Generate();break;
                    case 3: ClearPreview();break;
                }
                BoroughPad.Consume();
            }
            return true;
        }
        if(BoroughPad.Back||BoroughPad.Confirm){
            padEditingOutline=false;BoroughPad.Consume();return true;
        }
        if(direction!=0)padPoint=(padPoint+workingOutline.Length+direction)%workingOutline.Length;
        var move=pad.rightStick.ReadValue();
        if(move.sqrMagnitude>.04f){
            float speed=Mathf.Max(previewOutline.maxX-previewOutline.minX,previewOutline.maxZ-previewOutline.minZ)*.24f;
            MoveOutlinePoint(padPoint,workingOutline[padPoint]+move*(speed*Time.unscaledDeltaTime));
        }
        return true;
    }

    internal bool OutlinePadEditing=>padEditingOutline;
    internal int OutlinePadPoint=>padPoint;
    internal Vector2 OutlinePoint(int index)=>workingOutline[index];

    internal bool CheckOutlineDrag()
    {
        if(previewOutline==null||workingOutline==null||workingOutline.Length<3)return false;
        var image=new Rect(0,0,780,412);
        var data=previewOutline;
        var original=workingOutline[0];
        var mouse=new Vector2(390+(original.x-data.centerX)*data.scale,206-(original.y-data.centerZ)*data.scale);
        var towardCenter=original*.85f;
        var target=mouse+new Vector2(towardCenter.x-original.x,original.y-towardCenter.y)*data.scale;
        return HandleOutlineInput(image,EventType.MouseDown,0,mouse)&&
            HandleOutlineInput(image,EventType.MouseDrag,0,target)&&
            HandleOutlineInput(image,EventType.MouseUp,0,target)&&outlineEdited&&
            Vector2.Distance(editedOutline[0],towardCenter)<.1f;
    }

    static bool ValidOutline(Vector2[] points)
    {
        bool centerInside=false;
        float twiceArea=0;
        float Cross(Vector2 a,Vector2 b)=>a.x*b.y-a.y*b.x;
        for(int i=0;i<points.Length;i++){
            var a=points[i];var b=points[(i+1)%points.Length];
            var delta=b-a;
            if(delta.sqrMagnitude<1)return false;
            var nearest=a+delta*Mathf.Clamp01(-Vector2.Dot(a,delta)/delta.sqrMagnitude);
            if(nearest.sqrMagnitude<64)return false;
            twiceArea+=Cross(a,b);
            if((a.y>0)!=(b.y>0)&&a.x+(b.x-a.x)*-a.y/(b.y-a.y)>0)centerInside=!centerInside;
            for(int j=i+2;j<points.Length;j++){
                if(i==0&&j==points.Length-1)continue;
                var c=points[j];var d=points[(j+1)%points.Length];
                if(Cross(delta,c-a)*Cross(delta,d-a)<0&&Cross(d-c,a-c)*Cross(d-c,b-c)<0)return false;
            }
        }
        return centerInside&&Mathf.Abs(twiceArea)>=24000;
    }

    void DrawBoundary(float x,float y){
        Label(new Rect(x,y+8,611,52),"REVIEW BOUNDARY",42,Cream,true);
        Label(new Rect(x,y+62,611,35),areaName+"  \u00b7  "+regionName,22,GlassPanel.Gold);
        var map=new Rect(x,y+110,611,325);
        if(boundaryMap){
            float fittedWidth=Mathf.Min(map.width,map.height*780/412);
            var image=new Rect(map.center.x-fittedWidth*.5f,map.center.y-fittedWidth*412/1560,fittedWidth,fittedWidth*412/780);
            GUI.DrawTexture(image,boundaryMap);
            DrawOutline(image);
        }
        else GUI.Label(map,previewError??"Loading mapped streets and the selected boundary\u2026",bodyStyle);
        Label(new Rect(x,y+441,611,30),wholeTown?"Town boundary \u00b7 gold outline marks the detailed core":"Boundary \u00b7 "+width+" \u00d7 "+depth+" m   \u00b7   North up",18,Cream);
        string hint=padEditingOutline?"D-pad select   RS move   "+BoroughPad.East+" done":BoroughPad.Active?"Select Edit points to shape the outline.":"Drag a point or edge to shape the boundary.";
        Label(new Rect(x,y+470,326,22),previewOutline!=null?hint:"\u00a9 OpenStreetMap contributors",15,GlassPanel.Seafoam);
        if(workingOutline!=null&&FormButton(new Rect(x+323,y+460,126,33),padEditingOutline?"Done":"Edit points",buttonStyle)){
            padEditingOutline=!padEditingOutline;
            padPoint=Mathf.Clamp(padPoint,0,workingOutline.Length-1);
        }
        if(previewOutline?.defaults!=null&&FormButton(new Rect(x+453,y+460,152,33),"Reset outline",buttonStyle)){
            ResetReviewOutline();
        }
        if(previewOutline!=null)Label(new Rect(x,y+491,435,17),"\u00a9 OpenStreetMap contributors",12,GlassPanel.Seafoam);
        if(BoundaryReady&&FormButton(new Rect(x,y+515,230,45),editing==null?"Generate area":"Rerender area",buttonStyle))Generate();
        if(previewError!=null&&FormButton(new Rect(x,y+515,230,45),"Retry map",buttonStyle)){ClearPreview();Generate();}
        if(FormButton(new Rect(x+250,y+515,210,45),"Adjust area",buttonStyle))ClearPreview();
    }
}
