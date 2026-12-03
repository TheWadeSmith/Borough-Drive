using System;
using System.Diagnostics;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

public sealed partial class DriveTitle
{
    Process previewProcess;
    Texture2D boundaryMap,initialBoundaryMap;
    string previewDirectory,previewError,moreMapError;
    bool reviewing,rectangle,rectangleChanged,extendMap;
    [Serializable] sealed class OutlinePreview {
        public float scale,centerX,centerZ,minX,maxX,minZ,maxZ,viewMinX,viewMaxX,viewMinZ,viewMaxZ;
        public Vector2[] points,defaults;
        public bool rectangular;
    }
    OutlinePreview previewOutline,initialPreviewOutline;
    Request previewRequest;
    Vector2[] areaOutline,workingOutline,editedOutline;
    bool outlineEdited;
    int draggedPoint=-1,pointerControl,padPoint;
    Vector2 dragOffset;
    bool padEditingOutline;
    int OutlineHandleCount=>rectangle?8:workingOutline.Length;
    internal bool BoundaryReady=>reviewing&&boundaryMap&&previewOutline!=null;
    void StartPreview(Request request){
        ClearPreview();
        reviewing=true;previewRequest=request;
        LoadPreview();
    }
    void LoadPreview(bool extend=false){
        try{
            previewDirectory=Directory.CreateDirectory(Path.Combine(Application.temporaryCachePath,"Area preview",Guid.NewGuid().ToString("N"))).FullName;
            string config=Path.Combine(previewDirectory,"request.json");
            File.WriteAllText(config,JsonUtility.ToJson(previewRequest));
            string view=extend?FormattableString.Invariant($" {workingOutline[0].x:R} {workingOutline[0].y:R} {workingOutline[2].x:R} {workingOutline[2].y:R}"):"";
            string tools=ToolFolder();
            var start=new ProcessStartInfo(Path.Combine(tools,"Runtime","python.exe"),
                "-B -X utf8 \""+Path.Combine(tools,"MapSource","area_preview.py")+"\" \""+config+"\""+view){
                WorkingDirectory=tools,UseShellExecute=false,CreateNoWindow=true};
            AreaSourceCache.Configure(start,CacheRoot,ReuseSources,LocationCatalog.UserFolder,LocationCatalog.Folder);
            previewProcess=Process.Start(start)??throw new IOException("Could not start the map preview.");
        }catch(Exception e){
            StopPreviewWorker();
            if(extend)moreMapError="Could not load more map. Drag to the edge to retry.";
            else previewError=e.Message;
        }
    }
    void StopPreviewWorker(){
        if(previewProcess!=null){
            try{if(!previewProcess.HasExited){previewProcess.Kill();previewProcess.WaitForExit(1500);}}
            catch(InvalidOperationException){}
            previewProcess.Dispose();previewProcess=null;
        }
        if(previewDirectory==null)return;
        try{Directory.Delete(previewDirectory,true);}catch(IOException e){UnityEngine.Debug.LogWarning(e.Message);}
        previewDirectory=null;
    }
    void ClearPreview(){
        ReleaseOutlinePointer();
        StopPreviewWorker();
        if(boundaryMap&&boundaryMap!=initialBoundaryMap)Destroy(boundaryMap);
        if(initialBoundaryMap)Destroy(initialBoundaryMap);
        boundaryMap=initialBoundaryMap=null;reviewing=false;previewError=moreMapError=null;
        previewRequest=null;previewOutline=initialPreviewOutline=null;workingOutline=editedOutline=null;
        outlineEdited=rectangleChanged=rectangle=extendMap=false;padPoint=0;padEditingOutline=false;
    }
    void FinishOutlineGesture(){
        if(!extendMap)return;
        extendMap=false;
        if(previewProcess==null){moreMapError=null;LoadPreview(true);}
    }
    void UpdatePreview(){
        if(previewProcess!=null&&previewProcess.HasExited){
            Texture2D image=null;
            try{
                if(previewProcess.ExitCode!=0){
                    var detail=Path.Combine(previewDirectory,"preview-error.txt");
                    throw new IOException(File.Exists(detail)?File.ReadAllText(detail):"Map service unavailable.");
                }
                var metadata=Path.Combine(previewDirectory,"preview-boundary.json");
                var data=JsonUtility.FromJson<OutlinePreview>(File.ReadAllText(metadata));
                if(data==null||!(data.scale>0)||data.points==null||data.points.Length<3||data.defaults==null)
                    throw new IOException("The map boundary could not be read.");
                image=new Texture2D(2,2,TextureFormat.RGB24,false);
                if(!image.LoadImage(File.ReadAllBytes(Path.Combine(previewDirectory,"preview.png"))))
                    throw new IOException("The map image could not be read.");
                if(boundaryMap&&boundaryMap!=initialBoundaryMap)Destroy(boundaryMap);
                previewOutline=data;boundaryMap=image;image=null;
                if(initialPreviewOutline==null){
                    initialPreviewOutline=data;initialBoundaryMap=boundaryMap;
                    rectangle=data.rectangular;workingOutline=(Vector2[])data.points.Clone();
                }
            }catch(Exception e){
                if(image)Destroy(image);
                if(boundaryMap)moreMapError="Could not load more map. Drag to the edge to retry.";
                else previewError=e.Message;
            }
            StopPreviewWorker();
        }
        var k=Keyboard.current;
        if(k?.escapeKey.wasPressedThisFrame==true){ClearPreview();return;}
        if(BoundaryReady&&(k?.enterKey.wasPressedThisFrame==true))Generate();
    }
    void ReleaseOutlinePointer(){
        if(pointerControl!=0&&GUIUtility.hotControl==pointerControl)GUIUtility.hotControl=0;
        pointerControl=0;draggedPoint=-1;
    }
    void OnApplicationFocus(bool focused){
        if(!focused){ReleaseOutlinePointer();extendMap=false;}
    }

    Vector2 OutlineScreenPoint(Rect image,Vector2 point){
        var data=previewOutline;
        return image.center+new Vector2(point.x-data.centerX,data.centerZ-point.y)*(data.scale*image.width/780);
    }
    Vector2 OutlineMapPoint(Rect image,Vector2 point){
        var data=previewOutline;
        var delta=(point-image.center)/(data.scale*image.width/780);
        return new Vector2(data.centerX+delta.x,data.centerZ-delta.y);
    }
    void DrawOutline(Rect image)
    {
        if(previewOutline==null||workingOutline==null||workingOutline.Length<3)return;
        int control=GUIUtility.GetControlID(FocusType.Passive);
        var input=Event.current;
        var type=input.GetTypeForControl(control);
        if(GUI.enabled&&HandleOutlineInput(image,type,input.button,input.mousePosition)){
            if(type==EventType.MouseDown){pointerControl=control;GUIUtility.hotControl=control;}
            else if(type==EventType.MouseUp)ReleaseOutlinePointer();
            input.Use();
        }
        if(input.type!=EventType.Repaint)return;
        var previous=GUI.color;
        var line=rectangle?new Color(.35f,.75f,1):new Color(.32f,.92f,.82f);
        if(rectangle){
            var lower=OutlineScreenPoint(image,workingOutline[0]);var upper=OutlineScreenPoint(image,workingOutline[2]);
            var area=Rect.MinMaxRect(lower.x,upper.y,upper.x,lower.y);
            GUI.color=new Color(line.r,line.g,line.b,.16f);
            GUI.DrawTexture(area,Texture2D.whiteTexture);
            GUI.color=line;
            GUI.DrawTexture(new Rect(area.xMin,area.yMin-1,area.width,2),Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(area.xMin,area.yMax-1,area.width,2),Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(area.xMin-1,area.yMin,2,area.height),Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(area.xMax-1,area.yMin,2,area.height),Texture2D.whiteTexture);
        }
        else for(int i=0;i<workingOutline.Length;i++){
            var a=OutlineScreenPoint(image,workingOutline[i]);
            var b=OutlineScreenPoint(image,workingOutline[(i+1)%workingOutline.Length]);
            var direction=b-a;var matrix=GUI.matrix;
            var rotation=Quaternion.Euler(0,0,Mathf.Atan2(direction.y,direction.x)*Mathf.Rad2Deg);
            GUI.matrix=matrix*Matrix4x4.TRS(new Vector3(a.x,a.y,0),rotation,Vector3.one);
            GUI.color=line;
            GUI.DrawTexture(new Rect(0,-1,direction.magnitude,2),Texture2D.whiteTexture);
            GUI.matrix=matrix;
        }
        for(int i=0;i<OutlineHandleCount;i++){
            var center=OutlineScreenPoint(image,OutlineHandlePoint(i));
            Vector2 size=rectangle?(i<4?new Vector2(12,12):i%2==0?new Vector2(18,7):new Vector2(7,18)):new Vector2(6,6);
            if(rectangle){
                var bounds=OutlineScreenPoint(image,workingOutline[2])-OutlineScreenPoint(image,workingOutline[0]);
                float gap=Mathf.Min(bounds.x,-bounds.y)*.4f;
                size=new Vector2(Mathf.Min(size.x,gap),Mathf.Min(size.y,gap));
            }
            GUI.color=new Color(.08f,.16f,.21f);
            GUI.DrawTexture(new Rect(center-size*.5f-Vector2.one,size+2*Vector2.one),Texture2D.whiteTexture);
            GUI.color=draggedPoint==i||padEditingOutline&&padPoint==i?GlassPanel.Gold:rectangle?line:Cream;
            GUI.DrawTexture(new Rect(center-size*.5f,size),Texture2D.whiteTexture);
        }
        GUI.color=previous;
    }

    Vector2 OutlineHandlePoint(int index)=>rectangle&&index>=4
        ?(workingOutline[index-4]+workingOutline[(index-3)%4])*.5f:workingOutline[index];

    bool HandleOutlineInput(Rect image,EventType type,int button,Vector2 mouse)
    {
        if(previewProcess!=null)return false;
        if(type==EventType.MouseDown&&button==0&&image.Contains(mouse)){
            draggedPoint=-1;
            float best=rectangle?169:100;
            for(int i=0;i<OutlineHandleCount;i++){
                float distance=(OutlineScreenPoint(image,OutlineHandlePoint(i))-mouse).sqrMagnitude;
                if(distance<best){best=distance;draggedPoint=i;}
            }
            if(draggedPoint<0&&(rectangle||workingOutline.Length<128)){
                best=rectangle?100:49;int edge=-1;float fraction=0;
                for(int i=0;i<workingOutline.Length;i++){
                    var a=OutlineScreenPoint(image,workingOutline[i]);
                    var delta=OutlineScreenPoint(image,workingOutline[(i+1)%workingOutline.Length])-a;
                    float t=Mathf.Clamp01(Vector2.Dot(mouse-a,delta)/Mathf.Max(1,delta.sqrMagnitude));
                    float distance=(a+delta*t-mouse).sqrMagnitude;
                    if(distance<best&&t>.01f&&t<.99f){edge=i;best=distance;fraction=t;}
                }
                if(edge>=0&&rectangle)draggedPoint=edge+4;
                else if(edge>=0){
                    var split=Vector2.Lerp(workingOutline[edge],workingOutline[(edge+1)%workingOutline.Length],fraction);
                    var vertices=new System.Collections.Generic.List<Vector2>(workingOutline);
                    draggedPoint=edge+1;vertices.Insert(draggedPoint,split);workingOutline=vertices.ToArray();
                }
            }
            if(draggedPoint>=0){
                padEditingOutline=false;extendMap=false;
                dragOffset=OutlineHandlePoint(draggedPoint)-OutlineMapPoint(image,mouse);
            }
            return draggedPoint>=0;
        }else if(type==EventType.MouseDrag&&draggedPoint>=0){
            MoveOutlineHandle(draggedPoint,OutlineMapPoint(image,mouse)+dragOffset);
            return true;
        }else if(type==EventType.MouseUp&&button==0&&draggedPoint>=0){
            draggedPoint=-1;FinishOutlineGesture();return true;
        }
        return false;
    }

    void MoveOutlineHandle(int index,Vector2 position){
        if(rectangle){ResizeOutline(index,position);return;}
        var data=previewOutline;
        position=new Vector2(Mathf.Clamp(position.x,data.minX,data.maxX),Mathf.Clamp(position.y,data.minZ,data.maxZ));
        var saved=workingOutline[index];
        workingOutline[index]=position;
        if(ValidOutline(workingOutline)&&(saved-position).sqrMagnitude>.0001f){
            editedOutline=workingOutline;outlineEdited=true;
        }else workingOutline[index]=saved;
    }

    const double LatitudeMetres=111070;
    static double LongitudeMetres(double latitude)=>111320*Math.Cos(latitude*Math.PI/180);
    double LatitudeAt(double z)=>previewRequest.latitude+z/LatitudeMetres;
    static float ResizeSide(float desired,float opposite,int sign,float min,float max)=>
        opposite+sign*Mathf.Clamp(sign*(desired-opposite),min,max);

    void ResizeOutline(int index,Vector2 position){
        int xSide=index switch {0 or 3 or 7=>-1,1 or 2 or 5=>1,_=>0};
        int zSide=index switch {0 or 1 or 4=>-1,2 or 3 or 6=>1,_=>0};
        var lower=workingOutline[0];var upper=workingOutline[2];var data=previewOutline;
        double sx=LongitudeMetres(previewRequest.latitude);
        double XScale(float a,float b)=>LongitudeMetres(LatitudeAt(((double)a+b)*.5))/sx;
        extendMap=false;
        if(zSide!=0){
            float fixedZ=zSide<0?upper.y:lower.y;
            float desired=Mathf.Clamp(position.y,data.viewMinZ,data.viewMaxZ);
            float next=ResizeSide(desired,fixedZ,zSide,MinAreaSide,MaxAreaSide);
            float minZ=(float)(2*(-80-previewRequest.latitude)*LatitudeMetres-fixedZ);
            float maxZ=(float)(2*(80-previewRequest.latitude)*LatitudeMetres-fixedZ);
            next=Mathf.Clamp(next,minZ,maxZ);
            // A north/south edge keeps both longitudes. At maximum width that
            // can limit travel toward the equator.
            if(xSide==0&&(upper.x-lower.x)*XScale(next,fixedZ)>MaxAreaSide+.001){
                float valid=zSide<0?lower.y:upper.y,invalid=next;
                for(int i=0;i<18;i++){
                    float middle=(valid+invalid)*.5f;
                    if((upper.x-lower.x)*XScale(middle,fixedZ)<=MaxAreaSide+.001)valid=middle;
                    else invalid=middle;
                }
                next=valid;
            }
            extendMap=Mathf.Abs(next-desired)<.01f&&position.y!=desired&&Mathf.Abs(next-fixedZ)<MaxAreaSide-.01f;
            if(zSide<0)lower.y=next;else upper.y=next;
        }
        if(xSide!=0){
            float fixedX=xSide<0?upper.x:lower.x;
            float desired=Mathf.Clamp(position.x,data.viewMinX,data.viewMaxX);
            float ratio=(float)XScale(lower.y,upper.y);
            float next=ResizeSide(desired,fixedX,xSide,MinAreaSide/ratio,MaxAreaSide/ratio);
            float minX=(float)(2*(-180-previewRequest.longitude)*sx-fixedX);
            float maxX=(float)(2*(180-previewRequest.longitude)*sx-fixedX);
            next=Mathf.Clamp(next,minX,maxX);
            extendMap|=Mathf.Abs(next-desired)<.01f&&position.x!=desired&&Mathf.Abs(next-fixedX)*ratio<MaxAreaSide-.01f;
            if(xSide<0)lower.x=next;else upper.x=next;
        }
        if(lower==workingOutline[0]&&upper==workingOutline[2])return;
        workingOutline[0]=lower;workingOutline[1]=new Vector2(upper.x,lower.y);
        workingOutline[2]=upper;workingOutline[3]=new Vector2(lower.x,upper.y);
        rectangleChanged=true;
    }

    static int GeneratorSide(double size)=>Mathf.Clamp((int)Math.Ceiling(size-.001),MinAreaSide,MaxAreaSide);
    (double Width,double Depth) RectangleSize(double latitude){
        var span=workingOutline[2]-workingOutline[0];
        return (span.x*LongitudeMetres(latitude)/LongitudeMetres(previewRequest.latitude),span.y);
    }
    void ApplyResizedRectangle(Request request){
        if(!rectangleChanged)return;
        var lower=workingOutline[0];var upper=workingOutline[2];
        request.latitude=Math.Max(-80,Math.Min(80,LatitudeAt(((double)lower.y+upper.y)*.5)));
        double lon=previewRequest.longitude+((double)lower.x+upper.x)*.5/LongitudeMetres(previewRequest.latitude);
        request.longitude=Math.Max(-180,Math.Min(180,lon));
        if(Math.Abs(request.latitude-previewRequest.latitude)>1e-9||Math.Abs(request.longitude-previewRequest.longitude)>1e-9)
            request.countryCode=null;
        var (width,depth)=RectangleSize(request.latitude);
        request.width=GeneratorSide(width);request.depth=GeneratorSide(depth);
        // The generator frame has whole-metre dimensions. Keep the exact
        // playable sides within it so rounding never moves the anchored corner.
        float x=(float)(width*.5),z=(float)(depth*.5);
        request.boundary=Math.Abs(width-request.width)<=.001&&Math.Abs(depth-request.depth)<=.001
            ?null:new[]{new Vector2(-x,-z),new Vector2(x,-z),new Vector2(x,z),new Vector2(-x,z)};
    }

    void ResetReviewOutline(){
        ReleaseOutlinePointer();StopPreviewWorker();
        if(boundaryMap!=initialBoundaryMap)Destroy(boundaryMap);
        boundaryMap=initialBoundaryMap;previewOutline=initialPreviewOutline;
        workingOutline=(Vector2[])previewOutline.defaults.Clone();editedOutline=null;outlineEdited=true;padPoint=0;
        rectangle=!wholeTown;rectangleChanged=extendMap=false;moreMapError=null;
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
                    case 0: ReleaseOutlinePointer();extendMap=false;padEditingOutline=true;break;
                    case 1: ResetReviewOutline();break;
                    case 2: Generate();break;
                    case 3: ClearPreview();break;
                }
                BoroughPad.Consume();
            }
            return true;
        }
        if(BoroughPad.Back||BoroughPad.Confirm){
            padEditingOutline=false;FinishOutlineGesture();BoroughPad.Consume();return true;
        }
        if(direction!=0){
            FinishOutlineGesture();
            padPoint=(padPoint+OutlineHandleCount+direction)%OutlineHandleCount;
        }
        if(previewProcess!=null||draggedPoint>=0)return true;
        var move=pad.rightStick.ReadValue();
        if(move.sqrMagnitude>.04f){
            float speed=Mathf.Max(previewOutline.viewMaxX-previewOutline.viewMinX,previewOutline.viewMaxZ-previewOutline.viewMinZ)*.24f;
            MoveOutlineHandle(padPoint,OutlineHandlePoint(padPoint)+move*(speed*Time.unscaledDeltaTime));
        }else FinishOutlineGesture();
        return true;
    }

    internal bool OutlinePadEditing=>padEditingOutline;
    internal int OutlinePadPoint=>padPoint;
    internal Vector2 OutlinePoint(int index)=>OutlineHandlePoint(index);

    internal bool CheckOutlineDrag()
    {
        if(previewOutline==null||workingOutline==null||workingOutline.Length<3)return false;
        var image=new Rect(0,0,780,412);
        var original=workingOutline[0];
        var mouse=OutlineScreenPoint(image,original);
        var towardCenter=rectangle?Vector2.Lerp(original,workingOutline[2],.15f):original*.85f;
        var target=OutlineScreenPoint(image,towardCenter);
        return HandleOutlineInput(image,EventType.MouseDown,0,mouse)&&
            HandleOutlineInput(image,EventType.MouseDrag,0,target)&&
            HandleOutlineInput(image,EventType.MouseUp,0,target)&&(rectangle?rectangleChanged:outlineEdited)&&
            Vector2.Distance(workingOutline[0],towardCenter)<.1f;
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
        string size=width+" \u00d7 "+depth;
        if(rectangleChanged){
            var (w,d)=RectangleSize(LatitudeAt(((double)workingOutline[0].y+workingOutline[2].y)*.5));
            size=$"{GeneratorSide(w):N0} \u00d7 {GeneratorSide(d):N0}";
        }
        Label(new Rect(x,y+435,611,25),wholeTown?"Town boundary \u00b7 gold outline marks the detailed core":"Area range \u00b7 "+size+" m   \u00b7   North up",18,Cream);
        string editLabel=rectangle?"Resize area":"Edit points";
        string hint=padEditingOutline?"D-pad select   RS move   "+BoroughPad.East+" done"
            :BoroughPad.Active?(rectangle?"Select Resize area to move a handle.":"Select Edit points to shape the outline.")
            :rectangle?"Drag a corner or side to resize the area.":"Drag a point or edge to shape the outline.";
        if(previewOutline!=null)Label(new Rect(x,y+464,320,24),
            previewProcess!=null?"Loading more mapped streets…":moreMapError??hint,15,GlassPanel.Seafoam);
        if(workingOutline!=null&&FormButton(new Rect(x+323,y+460,126,33),padEditingOutline?"Done":editLabel,buttonStyle)){
            padEditingOutline=!padEditingOutline;
            padPoint=Mathf.Clamp(padPoint,0,OutlineHandleCount-1);
            if(!padEditingOutline)FinishOutlineGesture();
        }
        if(previewOutline?.defaults!=null&&FormButton(new Rect(x+453,y+460,152,33),"Reset outline",buttonStyle)){
            ResetReviewOutline();
        }
        if(previewOutline!=null)Label(new Rect(x,y+491,435,17),"\u00a9 OpenStreetMap contributors",12,GlassPanel.Seafoam);
        if(BoundaryReady&&FormButton(new Rect(x,y+515,230,45),editing==null?"Generate area":"Rerender area",buttonStyle))Generate();
        if(previewError!=null&&FormButton(new Rect(x,y+515,230,45),"Retry map",buttonStyle)){ClearPreview();Generate();}
        if(FormButton(new Rect(x+250,y+515,210,45),"Adjust area",buttonStyle))ClearPreview();
        if(!string.IsNullOrEmpty(feedback))Label(new Rect(x,y+563,611,25),feedback,15,Amber);
    }
}
