using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

public partial class DriveHud
{
    struct RoadLabel { public string street;public Vector2 a,b;public float length; }
    readonly List<RoadLabel> roadLabels=new();
    readonly List<Rect> occupied=new();
    readonly HashSet<string> drawnNames=new();
    readonly List<Vector2> walkersOnMap=new();
    Vector2 atlasCenter,centerGoal;
    Vector2? waypoint;
    Vector2 pressPoint;
    bool movedDuringPress;
    internal bool HasWaypoint=>waypoint.HasValue;
    static readonly Color PinColor=new(.42f,.93f,.80f);
    float span=1,spanGoal=1,nextWalkers;
    float atlasAmount;
    string placeUnderPointer;
    internal float MapExpansion=>atlasAmount;
    bool atlasWasOpen,dragging;
    public bool FollowingCar {get;private set;}=true;
    public float MapZoom=>1/span;
    Rect AtlasUV=>new Rect(atlasCenter.x-span/2,atlasCenter.y-span/2,span,span);
    static Vector2 ClampCenter(Vector2 p,float extent){
        float margin=extent*.5f;
        return new Vector2(Mathf.Clamp(p.x,margin,1-margin),Mathf.Clamp(p.y,margin,1-margin));
    }
    void PrepareAtlas(){
        roadLabels.Clear();walkersOnMap.Clear();span=spanGoal=1;atlasCenter=centerGoal=Vector2.one*.5f;atlasWasOpen=false;atlasAmount=0;
        waypoint=null;placeUnderPointer=null;dragging=false;FollowingCar=true;
        addressIndices=null;
        labeledRoads=null;
        PreparePlaceIcons();
    }
    StreetLine[] labeledRoads;
    void BuildRoadLabels(){
        roadLabels.Clear();labeledRoads=session.Map.roads;
        foreach(var road in session.Map.roads){
            if(string.IsNullOrEmpty(road.name)||road.name=="Service lane"||road.name=="Parking aisle"||road.name.StartsWith("Unnamed ",System.StringComparison.Ordinal))continue;
            for(int i=1;i<road.points.Length;i++){
                var a=road.points[i-1];var b=road.points[i];float length=(b-a).magnitude;
                if(length<3)continue;
                roadLabels.Add(new RoadLabel{street=road.name,length=length,
                    a=MapUV(new Vector3(a.x,0,a.y)),b=MapUV(new Vector3(b.x,0,b.y))});
            }
        }
        roadLabels.Sort((a,b)=>b.length.CompareTo(a.length));
    }
    Rect AtlasFrame(float w,float h){
        float aspect=session.Map.WorldX/(float)session.Map.WorldZ;
        float mapWidth=Mathf.Min(w*.74f,(h-156)*aspect),mapHeight=mapWidth/aspect;
        return new Rect((w-mapWidth)/2,(h-mapHeight)/2+2,mapWidth,mapHeight);
    }
    Rect MinimapFrame(){
        var career=GetComponent<DriverCareer>();
        if(career&&career.CompactHud)return career.HasDispatchDetail?new Rect(8,height-156,192,130):new Rect(8,height-122,192,82);
        return new Rect(32,height-167,232,123);
    }
    Rect MinimapUV(DriveCar car,Rect frame){
        var p=MapUV(session.PlayerPosition);
        float w=session.Map.HasTown?Mathf.Min(.44f,300/session.Map.WorldX):.44f,h=w*(session.Map.WorldX/(float)session.Map.WorldZ)*frame.height/frame.width;
        return new Rect(Mathf.Clamp(p.x-w/2,0,1-w),Mathf.Clamp(p.y-h/2,0,1-h),w,h);
    }
    void LateUpdate(){
        UpdateNotice();
        if(session==null||!session.Ready)return;
        UpdateWheel();
        atlasAmount=Mathf.MoveTowards(atlasAmount,session.Car.MapOpen?1:0,Time.unscaledDeltaTime/.32f);
    }
    void DrawMapTransition(DriveCar car){
        float t=Mathf.SmoothStep(0,1,atlasAmount);
        var small=MinimapFrame();var large=AtlasFrame(width,height);
        var corner=Vector2.Lerp(small.position,large.position,t);
        var frame=new Rect(corner,Vector2.Lerp(small.size,large.size,t));
        var start=MinimapUV(car,small);var end=AtlasUV;
        float w=Mathf.Lerp(start.width,end.width,t);
        float h=w*(session.Map.WorldX/(float)session.Map.WorldZ)*frame.height/frame.width;
        var center=Vector2.Lerp(start.center,end.center,t);
        var uv=new Rect(Mathf.Clamp(center.x-w/2,0,1-w),Mathf.Clamp(center.y-h/2,0,1-h),w,h);
        float margin=Mathf.Lerp(3,15,t),header=58*t,footer=58*t;
        Box(frame.x-margin,frame.y-margin-header,frame.width+2*margin,frame.height+2*margin+header+footer,new Color(.045f,.16f,.20f,.96f));
        Box(frame.x-1,frame.y-1,frame.width+2,frame.height+2,line);
        DrawMapContents(car,frame,uv,true);
        var here=MapUV(session.PlayerPosition);
        if(uv.Contains(here))DrawMapMarker(frame,uv,here,session.PlayerHeading);
    }
    void FollowPlayer(){
        FollowingCar=true;dragging=false;centerGoal=ClampCenter(MapUV(session.PlayerPosition),spanGoal);
    }
    void ZoomMap(float steps,Vector2 anchor,bool pointer){
        float next=Mathf.Clamp(spanGoal*Mathf.Pow(.74f,steps),session.Map.HasTown?Mathf.Min(.08f,80/session.Map.WorldX):.08f,1);
        if(Mathf.Abs(next-spanGoal)<.0001f)return;
        if(pointer){
            // Keep the world position under the mouse fixed throughout the zoom.
            Vector2 offset=anchor-Vector2.one*.5f;
            centerGoal=ClampCenter(atlasCenter+offset*(span-next),next);
            FollowingCar=false;
        }
        spanGoal=next;
        if(FollowingCar)FollowPlayer();else centerGoal=ClampCenter(centerGoal,next);
    }
    void TickAtlas(DriveCar car){
        if(!atlasWasOpen){
            atlasWasOpen=true;FollowPlayer();atlasCenter=centerGoal;span=spanGoal;nextWalkers=0;
        }
        float units=Mathf.Max(.35f,Mathf.Min(Screen.width/1440f,Screen.height/810f));
        Rect frame=AtlasFrame(Screen.width/units,Screen.height/units);
        var mouse=Mouse.current;var kb=Keyboard.current;var pad=Gamepad.current;
        if(mouse!=null){
            Vector2 pointer=mouse.position.ReadValue();
            pointer=new Vector2(pointer.x,Screen.height-pointer.y)/units;
            if(mouse.rightButton.wasPressedThisFrame&&frame.Contains(pointer)&&atlasAmount>=1){
                Vector2 anchor=new((pointer.x-frame.x)/frame.width,(frame.yMax-pointer.y)/frame.height);
                ToggleWaypoint(AtlasUV.position+anchor*span,frame);
            }
            if(mouse.leftButton.wasPressedThisFrame){
                dragging=atlasAmount>=1&&frame.Contains(pointer);pressPoint=pointer;movedDuringPress=false;
            }
            if(dragging&&(pointer-pressPoint).sqrMagnitude>25)movedDuringPress=true;
            if(mouse.leftButton.wasReleasedThisFrame&&dragging&&!movedDuringPress&&frame.Contains(pointer)){
                var anchor=new Vector2((pointer.x-frame.x)/frame.width,(frame.yMax-pointer.y)/frame.height);
                TeleportFromMap(AtlasUV.position+anchor*span);dragging=false;
                if(!car.MapOpen)return;
            }
            if(!mouse.leftButton.isPressed)dragging=false;
            float wheel=mouse.scroll.ReadValue().y;
            if(Mathf.Abs(wheel)>.001f&&frame.Contains(pointer)){
                var anchor=new Vector2((pointer.x-frame.x)/frame.width,1-(pointer.y-frame.y)/frame.height);
                ZoomMap(Mathf.Sign(wheel)*Mathf.Clamp(Mathf.Abs(wheel)/120,.35f,3),anchor,true);
            }
            if(dragging&&movedDuringPress&&spanGoal<1){
                Vector2 delta=mouse.delta.ReadValue()/units;
                if(delta.sqrMagnitude>.01f){
                    centerGoal=ClampCenter(centerGoal-new Vector2(delta.x/frame.width,delta.y/frame.height)*span,spanGoal);
                    FollowingCar=false;
                }
            }
        }
        if(kb?.equalsKey.wasPressedThisFrame==true||kb?.numpadPlusKey.wasPressedThisFrame==true||pad?.rightShoulder.wasPressedThisFrame==true)ZoomMap(1,Vector2.one*.5f,false);
        if(kb?.minusKey.wasPressedThisFrame==true||kb?.numpadMinusKey.wasPressedThisFrame==true||pad?.leftShoulder.wasPressedThisFrame==true)ZoomMap(-1,Vector2.one*.5f,false);
        Vector2 pan=pad?.rightStick.ReadValue()??Vector2.zero;
        pan+=new Vector2((kb?.rightArrowKey.isPressed==true?1:0)-(kb?.leftArrowKey.isPressed==true?1:0),(kb?.upArrowKey.isPressed==true?1:0)-(kb?.downArrowKey.isPressed==true?1:0));
        if(pan.sqrMagnitude>.03f&&spanGoal<1){FollowingCar=false;centerGoal=ClampCenter(centerGoal+Vector2.ClampMagnitude(pan,1)*spanGoal*Time.unscaledDeltaTime*.85f,spanGoal);}
        if(kb?.fKey.wasPressedThisFrame==true||pad?.rightStickButton.wasPressedThisFrame==true)FollowPlayer();
        if(atlasAmount>=1&&(kb?.pKey.wasPressedThisFrame==true||pad?.buttonWest.wasPressedThisFrame==true))ToggleWaypoint(atlasCenter,frame);
        if(atlasAmount>=1&&pad?.buttonSouth.wasPressedThisFrame==true){TeleportFromMap(atlasCenter);if(!car.MapOpen)return;}
        if(FollowingCar)centerGoal=ClampCenter(MapUV(session.PlayerPosition),spanGoal);
        float ease=1-Mathf.Exp(-17*Time.unscaledDeltaTime);
        span=Mathf.Lerp(span,spanGoal,ease);atlasCenter=ClampCenter(Vector2.Lerp(atlasCenter,centerGoal,ease),span);
        if(Time.unscaledTime>=nextWalkers){
            nextWalkers=Time.unscaledTime+.14f;walkersOnMap.Clear();
            placeUnderPointer=null;
            if(MapZoom>=1.8f && session.Map.places!=null){
                var pointer=frame.center;
                if(mouse!=null&&!car.PadActive){
                    pointer=mouse.position.ReadValue();
                    pointer=new Vector2(pointer.x,Screen.height-pointer.y)/units;
                }
                if(frame.Contains(pointer)){
                    Vector2 center=new((AtlasUV.x+(pointer.x-frame.x)/frame.width*span-.5f)*2*session.Map.WorldX,
                        (AtlasUV.y+(frame.yMax-pointer.y)/frame.height*span-.5f)*2*session.Map.WorldZ);
                    float best=Mathf.Pow(Mathf.Clamp(24f*span*2*session.Map.WorldX/frame.width,4,15),2);
                    var place=NearestAddress(center,best);
                    if(place!=null)placeUnderPointer=string.IsNullOrEmpty(place.name)?place.address:string.IsNullOrEmpty(place.address)?place.name:place.name+" · "+place.address;
                }
            }
            if(MapZoom>=2.4f)foreach(var p in session.Crowd.people){
                if(!p||!p.isActiveAndEnabled)continue;
                var uv=MapUV(p.SnapshotPosition);if(AtlasUV.Contains(uv))walkersOnMap.Add(uv);
            }
        }
    }
    int[] addressIndices;
    DistrictPlace NearestAddress(Vector2 center,float radiusSquared){
        var places=session.Map.places;
        if(addressIndices==null){
            var valid=new List<int>(places.Length);
            for(int i=0;i<places.Length;i++){
                var place=places[i];
                if(place!=null&&float.IsFinite(place.x)&&float.IsFinite(place.z))valid.Add(i);
            }
            addressIndices=valid.ToArray();
            System.Array.Sort(addressIndices,(a,b)=>places[a].x.CompareTo(places[b].x));
        }
        float radius=Mathf.Sqrt(radiusSquared),west=center.x-radius,east=center.x+radius;
        int low=0,high=addressIndices.Length;
        while(low<high){int mid=low+(high-low)/2;if(places[addressIndices[mid]].x<west)low=mid+1;else high=mid;}
        int best=-1;
        for(int i=low;i<addressIndices.Length;i++){
            int index=addressIndices[i];var place=places[index];
            if(place.x>east)break;
            float dx=place.x-center.x,dz=place.z-center.y,distance=dx*dx+dz*dz;
            if(distance<radiusSquared||(best>=0&&distance==radiusSquared&&index<best)){radiusSquared=distance;best=index;}
        }
        return best<0?null:places[best];
    }
    static Vector2 AtlasPoint(Rect frame,Rect uv,Vector2 p)=>new Vector2(frame.x+(p.x-uv.x)*frame.width/uv.width,frame.yMax-(p.y-uv.y)*frame.height/uv.height);
    void TeleportFromMap(Vector2 uv){
        if(CheatsLocked){Say("Teleport  ·  "+GetComponent<DriverCareer>().CheatLockNote);return;}
        var target=new Vector2((uv.x-.5f)*2*session.Map.WorldX,(uv.y-.5f)*2*session.Map.WorldZ);
        session.Town?.PrepareAt(target);
        if(session.Foot.MapTeleport(target,out var message)){session.Car.CloseMap();FollowingCar=true;}
        Say(message);
    }
    void ToggleWaypoint(Vector2 point,Rect frame){
        Vector3? destination=null;
        if(waypoint.HasValue&&(AtlasPoint(frame,AtlasUV,waypoint.Value)-AtlasPoint(frame,AtlasUV,point)).sqrMagnitude<14*14)waypoint=null;
        else{
            var map=session.Map;
            var at=new Vector2((point.x-.5f)*2*map.WorldX,(point.y-.5f)*2*map.WorldZ);
            if(session.Location.area!=null&&map.Boundary&&!map.Boundary.Contains(at,.05f))return;
            waypoint=point;
            destination=new Vector3(at.x,map.ground.Height(at.x,at.y),at.y);
        }
        var gps=GetComponent<DriverCareer>();if(gps)gps.SetManualGps(destination);
        session.Feel.Play(CityFeel.Cue.Confirm);
    }
    // Intersect a projected segment with one axis of the visible map.
    static bool ClipRouteAxis(float origin,float delta,float min,float max,ref float enter,ref float leave){
        if(Mathf.Abs(delta)<.0001f)return origin>=min&&origin<=max;
        float first=(min-origin)/delta,last=(max-origin)/delta;
        enter=Mathf.Max(enter,Mathf.Min(first,last));
        leave=Mathf.Min(leave,Mathf.Max(first,last));
        return enter<=leave;
    }
    void DrawGpsRoute(Rect frame,Rect uv,List<Vector3> route){
        if(Event.current.type!=EventType.Repaint||route.Count<2)return;
        // Rotate in the HUD's coordinate system. Rotating an IMGUI clip group also
        // rotates its scissor and can detach the line from the projected streets.
        var matrix=GUI.matrix;
        var a=AtlasPoint(frame,uv,MapUV(route[0]));
        const float margin=3;
        for(int i=1;i<route.Count;i++){
            var b=AtlasPoint(frame,uv,MapUV(route[i]));
            var delta=b-a;
            float enter=0,leave=1;
            if(ClipRouteAxis(a.x,delta.x,frame.xMin+margin,frame.xMax-margin,ref enter,ref leave)
                &&ClipRouteAxis(a.y,delta.y,frame.yMin+margin,frame.yMax-margin,ref enter,ref leave)){
                float length=delta.magnitude*(leave-enter);
                if(length>.1f){
                    var from=a+delta*enter;
                    float angle=Mathf.Atan2(delta.y,delta.x)*Mathf.Rad2Deg;
                    GUI.matrix=matrix*Matrix4x4.TRS(from,Quaternion.AngleAxis(angle,Vector3.forward),Vector3.one);
                    Box(0,-3,length,6,ink);
                    Box(0,-1.8f,length,3.6f,PinColor);
                    GUI.matrix=matrix;
                }
            }
            a=b;
        }
        if(frame.Contains(a)){
            GUI.BeginGroup(frame);
            var p=a-frame.position;
            Box(p.x-7,p.y-7,14,14,ink);Box(p.x-5,p.y-5,10,10,PinColor);
            Box(p.x-2,p.y-2,4,4,ink);
            GUI.EndGroup();
        }
    }
    void DrawWaypoint(Rect frame,Rect uv){
        var career=GetComponent<DriverCareer>();
        if(career?.guidance!=null)DrawGpsRoute(frame,uv,career.guidance);
        if(career&&career.Active)
        {
            var focus=career.MapFocus;
            if(session.GraphicsOptions.HudMode<2)
                foreach(var job in career.Mine.jobs)
                    if(job!=focus&&career.ShowsJobMarker(job))DrawJobMapMarker(frame,uv,job,false);
            if(focus!=null&&career.ShowsJobMarker(focus))DrawJobMapMarker(frame,uv,focus,true);
        }
        if(!waypoint.HasValue||!uv.Contains(waypoint.Value))return;
        Vector2 p=AtlasPoint(frame,uv,waypoint.Value);
        GUI.BeginGroup(frame);
        p-=frame.position;
        p.y-=session.Feel.UiPulse*40;
        Box(p.x-2,p.y-10,4,11,ink);Box(p.x-1,p.y-10,2,10,PinColor);
        Box(p.x-2,p.y-16,13,9,ink);Box(p.x,p.y-14,9,5,PinColor);
        GUI.EndGroup();
    }
    void DrawJobMapMarker(Rect frame,Rect uv,CareerJob job,bool focused)
    {
        var world=DriverCareer.StopPosition(job,session.Foot.Mode!=DriverMode.Walking);
        var p=AtlasPoint(frame,uv,MapUV(world));
        p.x=Mathf.Clamp(p.x,frame.xMin+18,frame.xMax-18);
        p.y=Mathf.Clamp(p.y,frame.yMin+12,frame.yMax-12);
        var color=DriverCareer.StopColor(job);
        if(!focused)color=Color.Lerp(color,ink,.38f);
        Box(p.x-16,p.y-9,32,18,ink);
        Label(p.x-15,p.y-9,30,18,job.StopSymbol,14,color,true,TextAnchor.MiddleCenter);
    }

    float ScaleDistance(Rect frame,Rect uv,float maxWidth,out float width){
        float perUnit=uv.width*2*session.Map.WorldX/frame.width;
        float target=perUnit*maxWidth,power=Mathf.Pow(10,Mathf.Floor(Mathf.Log10(target))),ratio=target/power;
        float metres=power*(ratio>=5?5:ratio>=2?2:1);
        width=metres/perUnit;return metres;
    }
    void DrawStreetNames(Rect frame,Rect uv){
        occupied.Clear();drawnNames.Clear();
        foreach(var mark in iconMarks)occupied.Add(mark.box);
        Vector2 car=AtlasPoint(frame,uv,MapUV(session.PlayerPosition));occupied.Add(new Rect(car.x-17,car.y-17,34,34));
        if(session.Link.Peer){var peer=AtlasPoint(frame,uv,MapUV(session.Link.Peer.DriverPosition));occupied.Add(new Rect(peer.x-12,peer.y-12,24,24));}
        if(waypoint.HasValue){var pin=AtlasPoint(frame,uv,waypoint.Value);occupied.Add(new Rect(pin.x-4,pin.y-18,18,21));}
        int limit=MapZoom<1.3f?12:22;
        foreach(var road in roadLabels){
            if(drawnNames.Count>=limit)break;
            if(drawnNames.Contains(road.street))continue;
            var a=AtlasPoint(frame,uv,road.a);var b=AtlasPoint(frame,uv,road.b);var d=b-a;
            float w=Mathf.Clamp(road.street.Length*7.4f+14,52,216);
            if(d.sqrMagnitude<w*w*.26f)continue;
            float t=Mathf.Clamp(Vector2.Dot(frame.center-a,d)/d.sqrMagnitude,.18f,.82f);
            var p=a+d*t;var rect=new Rect(p.x-w/2,p.y-14,w,19);
            if(rect.xMin<frame.x+4||rect.xMax>frame.xMax-4||rect.yMin<frame.y+4||rect.yMax>frame.yMax-4)continue;
            bool overlaps=false;var pad=new Rect(rect.x-7,rect.y-5,rect.width+14,rect.height+10);
            foreach(var used in occupied)if(used.Overlaps(pad)){overlaps=true;break;}
            if(overlaps)continue;
            occupied.Add(rect);drawnNames.Add(road.street);
            Box(rect.x,rect.y,rect.width,rect.height,new Color(.07f,.21f,.24f,.88f));
            Label(rect.x,rect.y,rect.width,rect.height,road.street,13,ivory,false,TextAnchor.MiddleCenter);
        }
    }
    bool AtlasButton(Rect r,string label,bool accent=false){
        bool hover=r.Contains(Event.current.mousePosition);
        Box(r.x,r.y,r.width,r.height,accent?GlassPanel.Gold:hover?new Color(.16f,.36f,.37f):new Color(.10f,.26f,.28f));
        Label(r.x,r.y,r.width,r.height,label,17,accent?ink:ivory,true,TextAnchor.MiddleCenter);
        return Event.current.button==0&&Hit(r);
    }
    void OpenStreetView(Vector2 pin){
        if(session.Location.area==null||!session.Location.area.TryGeoOrigin(out var lat,out var lon)){Say("No geographic reference for this area.");return;}
        var map=session.Map;
        var target=new Vector2((pin.x-.5f)*2*map.WorldX,(pin.y-.5f)*2*map.WorldZ);
        session.Town?.PrepareAt(target);
        var eye=target;float best=float.PositiveInfinity;
        foreach(var road in map.roads){
            for(int i=1;i<road.points.Length;i++){
                var a=road.points[i-1];var segment=road.points[i]-a;
                if(segment.sqrMagnitude<.01f)continue;
                var q=a+segment*Mathf.Clamp01(Vector2.Dot(target-a,segment)/segment.sqrMagnitude);
                float dist=(q-target).sqrMagnitude;
                if(dist<best){best=dist;eye=q;}
            }
        }
        var direction=target-eye;
        double heading=direction.sqrMagnitude>.25f?Mathf.Repeat(Mathf.Atan2(direction.x,direction.y)*Mathf.Rad2Deg,360):session.PlayerHeading;
        double y=lat+eye.y/111070.0,x=lon+eye.x/(111320.0*System.Math.Cos(lat*System.Math.PI/180));
        Application.OpenURL(System.FormattableString.Invariant($"https://www.google.com/maps/@?api=1&map_action=pano&viewpoint={y:F7},{x:F7}&heading={heading:F1}&pitch=0&fov=75"));
    }
    void DrawFullMap(DriveCar car){
        if(Event.current.type==EventType.Repaint&&labeledRoads!=session.Map.roads)BuildRoadLabels();
        Rect frame=AtlasFrame(width,height);var uv=AtlasUV;
        float x=frame.x,right=frame.xMax,top=frame.y-56;
        // Only the central chart has a backing. The driving camera stays visible
        // in both side gutters, including when the viewport is resized.
        GlassPanel.Draw(new Rect(x-15,top-23,frame.width+30,frame.height+148),null,18);
        Label(x,top-10,frame.width*.50f,19,session.Region.ToUpperInvariant(),12,soft);
        if(session.Map.HasTown)
            Label(x+frame.width*.5f,top-18,frame.width*.5f,19,"OpenFreeMap · © OpenMapTiles",12,soft,false,TextAnchor.MiddleRight);
        Label(x,top+7,frame.width*.56f,39,session.DistrictName.ToUpperInvariant(),32,ivory,true);
        if(AtlasButton(new Rect(right-226,top+3,39,34),"−"))ZoomMap(-1,Vector2.one*.5f,false);
        if(AtlasButton(new Rect(right-182,top+3,39,34),"+"))ZoomMap(1,Vector2.one*.5f,false);
        if(AtlasButton(new Rect(right-137,top+3,137,34),FollowingCar?"Following you":"Follow me",FollowingCar))FollowPlayer();
        Box(x-1,frame.y-1,frame.width+2,frame.height+2,line);
        DrawMapContents(car,frame,uv,true);
        if(Event.current.type==EventType.Repaint){
            foreach(var p in walkersOnMap){
                Vector2 q=AtlasPoint(frame,uv,p);
                if(q.x>x+3&&q.x<right-3&&q.y>frame.y+3&&q.y<frame.yMax-3)Box(q.x-1.5f,q.y-1.5f,3,3,new Color(.74f,.83f,.75f,.86f));
            }
            DrawStreetNames(frame,uv);
            if(car.PadActive){
                Vector2 c=frame.center;
                Box(c.x-8,c.y,5,1,ivory);Box(c.x+3,c.y,5,1,ivory);
                Box(c.x,c.y-8,1,5,ivory);Box(c.x,c.y+3,1,5,ivory);
            }
            var local=MapUV(session.PlayerPosition);if(uv.Contains(local))DrawMapMarker(frame,uv,local,session.PlayerHeading);
        }
        float bottom=frame.yMax+5;
        string hover=hoveredIcon??placeUnderPointer;
        string location=Time.unscaledTime<noticeUntil?notice:hover??(session.Street+"   ·   "+Mathf.RoundToInt(session.Foot.TravelSpeed*2.23694f)+" mph");
        var career=GetComponent<DriverCareer>();
        if(hover==null&&career&&career.GpsDestination!=null&&Time.unscaledTime>=noticeUntil)
            location="GPS   ·   "+career.GpsDestination;
        else if(waypoint.HasValue&&hover==null){
            Vector2 delta=Vector2.Scale(waypoint.Value-MapUV(session.PlayerPosition),new Vector2(2*session.Map.WorldX,2*session.Map.WorldZ));
            location+="   ·   Pin "+Mathf.RoundToInt(delta.magnitude)+" m";
        }
        bool reference=waypoint.HasValue&&session.Location.area!=null;
        Label(x,bottom,frame.width-(reference?289:133),29,location,hover==null?21:17,gold,true);
        if(reference&&AtlasButton(new Rect(right-276,bottom-1,143,28),"Street View ↗"))OpenStreetView(waypoint.Value);
        float metres=ScaleDistance(frame,uv,115,out float bar);
        Box(right-bar,bottom+19,bar,2,ivory);Box(right-bar,bottom+15,2,6,ivory);Box(right-2,bottom+15,2,6,ivory);
        Label(right-98,bottom-3,98,19,metres.ToString("0")+" m",13,soft,false,TextAnchor.MiddleRight);
        bool teleport=!CheatsLocked;
        string help=car.PadActive?(teleport?BoroughPad.South+" Move here   ":"")+"RS Pan   "+BoroughPad.West+" Pin   "+BoroughPad.LB+"/"+BoroughPad.RB+" Zoom":
            (teleport?"Click Teleport   ":"")+"Drag Pan   RMB Pin   Scroll Zoom";
        Label(x,bottom+30,frame.width-157,22,help,13,soft);
        Label(right-157,bottom+30,157,22,"© OpenStreetMap contributors",12,soft,false,TextAnchor.MiddleRight);
    }
}
