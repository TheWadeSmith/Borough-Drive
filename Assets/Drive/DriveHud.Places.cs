using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

public partial class DriveHud
{
    // Sprite order also determines which destination survives at overview scale.
    static readonly string[] IconKeys={"landmark","civic","medical","rail","culture","park","school","parking","lodging","food","bus","shop"};
    static readonly string[] IconNames={"Landmark","Civic building","Medical service","Station","Arts and culture","Park","School","Parking","Lodging","Food and drink","Bus stop","Shop"};
    struct MapPin {
        public Vector2 world;
        public int kind;
        public bool named;
        public string label;
    }
    struct PinLevel {
        public float spacing;
        public MapPin[] pins;
    }
    readonly List<PinLevel> pinLevels=new();
    [Serializable] internal struct IconMark { public Rect box;public int kind;public string label; }
    readonly List<IconMark> iconMarks=new();
    string hoveredIcon;
    Texture2D iconSheet;
    internal int VisiblePlaceCount=>iconMarks.Count;
    internal int VisibleIconCandidates {get;private set;}
    internal Rect FirstIconBox {
        get {
            foreach(var mark in iconMarks)if(mark.kind==1||mark.kind==2)return mark.box;
            return iconMarks.Count>0?iconMarks[0].box:default;
        }
    }
    internal string HoveredPlace=>hoveredIcon;

    void PreparePlaceIcons(){
        pinLevels.Clear();iconMarks.Clear();hoveredIcon=null;
        if(!iconSheet)iconSheet=Resources.Load<Texture2D>("MapPlaceIcons");
        var data=session.Map;
        var candidates=new List<MapPin>();
        void Add(float x,float z,int kind,string title,string address=null){
            if(!float.IsFinite(x)||!float.IsFinite(z)||Mathf.Abs(x)>data.WorldX||Mathf.Abs(z)>data.WorldZ)return;
            bool named=!string.IsNullOrWhiteSpace(title);
            string label=named?title+" · "+IconNames[kind]:IconNames[kind];
            if(!string.IsNullOrEmpty(address))label+=" · "+address;
            candidates.Add(new MapPin{world=new Vector2(x,z),kind=kind,label=label,named=named});
        }
        if(data.landmarks!=null)foreach(var site in data.landmarks)if(site!=null)Add(site.x,site.z,0,site.name);
        if(data.parks!=null)foreach(var park in data.parks)if(park!=null)Add(park.x,park.z,5,park.name);
        var classified=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(data.places!=null)foreach(var place in data.places){
            if(place==null||string.IsNullOrEmpty(place.icon))continue;
            int kind=Array.IndexOf(IconKeys,place.icon);
            if(kind<0)continue;
            Add(place.x,place.z,kind,place.name,place.address);
            if(!string.IsNullOrEmpty(place.name))classified.Add(place.name);
        }
        // Older saves already carry verified shop signs even without classified POIs.
        if(data.shopSigns!=null)foreach(var sign in data.shopSigns){
            if(sign!=null&&!string.IsNullOrEmpty(sign.tenant)&&!classified.Contains(sign.tenant))Add(sign.x,sign.z,11,sign.tenant);
        }
        candidates.Sort((a,b)=>{
            int priorityA=a.kind+(!a.named&&(a.kind==7||a.kind==10)?IconKeys.Length:0);
            int priorityB=b.kind+(!b.named&&(b.kind==7||b.kind==10)?IconKeys.Length:0);
            int c=priorityA.CompareTo(priorityB);
            if(c==0)c=b.named.CompareTo(a.named);
            if(c==0)c=string.CompareOrdinal(a.label,b.label);
            if(c==0)c=a.world.x.CompareTo(b.world.x);
            return c!=0?c:a.world.y.CompareTo(b.world.y);
        });
        // Coarser levels only consider survivors of the preceding level. Each level
        // is sorted west to east so panning only visits the visible longitude range.
        for(float spacing=4;candidates.Count>0;spacing*=2){
            var cells=new Dictionary<Vector2Int,List<Vector2>>();
            var kept=new List<MapPin>();
            foreach(var pin in candidates){
                var cell=Vector2Int.FloorToInt(pin.world/spacing);
                if(HasNeighbor(cells,cell,pin.world,spacing))continue;
                if(!cells.TryGetValue(cell,out var bucket))cells[cell]=bucket=new List<Vector2>(2);
                bucket.Add(pin.world);kept.Add(pin);
            }
            var sorted=kept.ToArray();
            Array.Sort(sorted,(a,b)=>a.world.x.CompareTo(b.world.x));
            pinLevels.Add(new PinLevel{spacing=spacing,pins=sorted});
            if(kept.Count<=1||spacing>=Mathf.Max(data.WorldX,data.WorldZ))break;
            candidates=kept;
        }
    }
    static bool HasNeighbor(Dictionary<Vector2Int,List<Vector2>> cells,Vector2Int cell,Vector2 pos,float distance){
        for(int y=-1;y<=1;y++)for(int x=-1;x<=1;x++){
            if(!cells.TryGetValue(new Vector2Int(cell.x+x,cell.y+y),out var bucket))continue;
            foreach(var other in bucket)if((pos-other).sqrMagnitude<distance*distance)return true;
        }
        return false;
    }
    void DrawPlaceIcons(Rect frame,Rect uv,bool expanded){
        if(Event.current.type!=EventType.Repaint)return;
        iconMarks.Clear();hoveredIcon=null;
        VisibleIconCandidates=0;
        if(!iconSheet||pinLevels.Count==0)return;
        float size=expanded?19:14;
        bool routing=GetComponent<DriverCareer>()?.guidance?.Count>1;
        float spacing=routing?(expanded?55:30):size+5;
        float required=spacing*uv.width*2*session.Map.WorldX/frame.width;
        int level=0;
        while(level+1<pinLevels.Count&&pinLevels[level].spacing<required)level++;
        var pins=pinLevels[level].pins;
        float west=(uv.xMin-.5f)*2*session.Map.WorldX,east=(uv.xMax-.5f)*2*session.Map.WorldX;
        int low=0,high=pins.Length;
        while(low<high){int mid=low+(high-low)/2;if(pins[mid].world.x<west)low=mid+1;else high=mid;}
        Vector2 pointer=frame.center;
        if(expanded&&!session.Car.PadActive&&Mouse.current!=null){
            var mouse=Mouse.current.position.ReadValue();
            pointer=new Vector2(mouse.x,Screen.height-mouse.y)/GUI.matrix.m00;
        }
        for(int i=low;i<pins.Length&&pins[i].world.x<=east;i++){
            VisibleIconCandidates++;
            var pin=pins[i];
            if(expanded&&MapZoom<1.5f&&!pin.named&&(pin.kind==7||pin.kind==10))continue;
            Vector2 point=MapUV(new Vector3(pin.world.x,0,pin.world.y));
            if(!uv.Contains(point))continue;
            var pos=AtlasPoint(frame,uv,point);
            var box=new Rect(pos.x-size/2,pos.y-size/2,size,size);
            if(box.xMin<frame.x||box.xMax>frame.xMax||box.yMin<frame.y||box.yMax>frame.yMax)continue;
            GUI.DrawTextureWithTexCoords(box,iconSheet,new Rect(pin.kind/(float)IconKeys.Length,0,1f/IconKeys.Length,1));
            iconMarks.Add(new IconMark{box=box,kind=pin.kind,label=pin.label});
            if(expanded&&box.Contains(pointer))hoveredIcon=pin.label;
        }
    }
}

