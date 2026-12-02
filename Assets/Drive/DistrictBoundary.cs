using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;

// World X/Z contours shared by the limits for walking, driving and edge mist.
public sealed class DistrictBoundary : MonoBehaviour
{
    const int VertexLimit=40000;
    readonly List<Vector2[]> rings=new();
    float halfX,halfZ;
    Mesh wall;
    public Collider WallCollider {get;private set;}
    public Texture2D DistanceField {get;private set;}
    public bool UsesMappedOutline {get;private set;}

    public void Initialize(DistrictData map,GeneratedArea area)
    {
        halfX=map.WorldX;halfZ=map.WorldZ;
        if(area!=null){
            if(map.HasTown)ReadTown(area);
            else ReadDistrict(area);
        }
        UsesMappedOutline=rings.Count>0;
        if(!UsesMappedOutline)rings.Add(map.HasTown?Rectangle():DistrictOutline(map));
        BuildWall(map.ground);
        DistanceField=BakeDistanceField();
    }

    Vector2[] Rectangle()=>new[]{new Vector2(-halfX,-halfZ),new Vector2(halfX,-halfZ),
        new Vector2(halfX,halfZ),new Vector2(-halfX,halfZ)};

    Vector2[] DistrictOutline(DistrictData map)
    {
        var corners=Rectangle();
        var outline=new List<Vector2>(8);
        float maximum=Mathf.Clamp(Mathf.Min(halfX,halfZ)*.18f,18,90);
        for(int i=0;i<corners.Length;i++){
            var corner=corners[i];
            var incoming=(corners[(i+3)%4]-corner).normalized;
            var outgoing=(corners[(i+1)%4]-corner).normalized;
            float cut=maximum;
            // Preserve any road corridor reaching the corner, including an oblique segment.
            foreach(var road in map.roads){
                if(road?.points==null)continue;
                float clearance=Mathf.Clamp(road.widthMetres*.75f+7,10,25);
                for(int j=1;j<road.points.Length&&cut>0;j++){
                    var a=road.points[j-1]-corner;
                    var b=road.points[j]-corner;
                    var u=new Vector2(Vector2.Dot(a,incoming),Vector2.Dot(a,outgoing));
                    var v=new Vector2(Vector2.Dot(b,incoming),Vector2.Dot(b,outgoing));
                    float near=0,far=1,range=cut+clearance;
                    if(!ClipAxis(u.x,v.x,range,ref near,ref far)||!ClipAxis(u.y,v.y,range,ref near,ref far))continue;
                    float first=Mathf.Lerp(u.x+u.y,v.x+v.y,near);
                    float last=Mathf.Lerp(u.x+u.y,v.x+v.y,far);
                    cut=Mathf.Clamp(Mathf.Min(first,last)-clearance,0,cut);
                }
            }
            foreach(var pad in new[]{map.spawn,map.guestSpawn}){
                if(pad==null||pad.Length<2)continue;
                var relative=new Vector2(pad[0],pad[1])-corner;
                cut=Mathf.Clamp(Vector2.Dot(relative,incoming+outgoing)-24,0,cut);
            }
            if(cut<2)outline.Add(corner);
            else{outline.Add(corner+incoming*cut);outline.Add(corner+outgoing*cut);}
        }
        return outline.ToArray();
    }

    static bool ClipAxis(float first,float last,float max,ref float near,ref float far)
    {
        float length=last-first;
        if(Mathf.Abs(length)<.0001f)return first>=0&&first<=max;
        float a=-first/length,b=(max-first)/length;
        near=Mathf.Max(near,Mathf.Min(a,b));
        far=Mathf.Min(far,Mathf.Max(a,b));
        return near<=far;
    }

    [Serializable] sealed class SavedOutline { public Vector2[] boundary; }

    void ReadDistrict(GeneratedArea area)
    {
        try{
            using var zip=ZipFile.OpenRead(area.path);
            if(zip.GetEntry("Sources/location.json")==null)return;
            var source=JsonUtility.FromJson<SavedOutline>(Encoding.UTF8.GetString(GeneratedArea.Read(zip,"Sources/location.json",65536)));
            var points=source?.boundary;
            if(points==null||points.Length<3||points.Length>128)return;
            foreach(var p in points)
                if(!float.IsFinite(p.x)||!float.IsFinite(p.y)||Mathf.Abs(p.x)>halfX+.02f||Mathf.Abs(p.y)>halfZ+.02f)return;
            rings.Add(points);
        }catch(Exception error) when(error is IOException||error is InvalidDataException||error is UnauthorizedAccessException||error is ArgumentException){
            Debug.LogWarning("Could not read the saved district outline: "+error.Message);
        }
    }

    void ReadTown(GeneratedArea area)
    {
        try{
            if(!area.TryGeoOrigin(out double latitude,out double longitude))return;
            using var zip=ZipFile.OpenRead(area.path);
            var geo=JObject.Parse(Encoding.UTF8.GetString(GeneratedArea.Read(zip,"Town/sources.json",16*1024*1024)))["boundary"];
            if(!(geo?["coordinates"] is JArray coordinates))return;
            IEnumerable<JToken> polygons=(string)geo["type"]=="Polygon"?new JToken[]{coordinates}:
                (string)geo["type"]=="MultiPolygon"?coordinates:null;
            if(polygons==null)return;
            double scale=111320*Math.Cos(latitude*Math.PI/180);
            int total=0;
            foreach(var polygon in polygons){
                if(!(polygon is JArray outlines))throw new InvalidDataException("Invalid municipal outline");
                foreach(var outline in outlines){
                    if(!(outline is JArray points)||points.Count<4||points.Count>VertexLimit-total)
                        throw new InvalidDataException("Invalid municipal outline size");
                    total+=points.Count;
                    var ring=new List<Vector2>(points.Count);
                    foreach(var item in points){
                        if(!(item is JArray coord)||coord.Count<2)throw new InvalidDataException("Invalid municipal boundary point");
                        float x=(float)(((double)coord[0]-longitude)*scale),z=(float)(((double)coord[1]-latitude)*111070);
                        if(!float.IsFinite(x)||!float.IsFinite(z)||Mathf.Abs(x)>halfX+2||Mathf.Abs(z)>halfZ+2)
                            throw new InvalidDataException("Municipal boundary point is outside its map extent");
                        var point=new Vector2(x,z);
                        if(ring.Count==0||(ring[ring.Count-1]-point).sqrMagnitude>1)ring.Add(point);
                    }
                    if(ring.Count>1&&(ring[0]-ring[ring.Count-1]).sqrMagnitude<=1)ring.RemoveAt(ring.Count-1);
                    if(ring.Count>=3)rings.Add(ring.ToArray());
                }
            }
        }catch(Exception error) when(error is IOException||error is InvalidDataException||error is UnauthorizedAccessException||
               error is Newtonsoft.Json.JsonException||error is ArgumentException||error is InvalidCastException||
               error is FormatException||error is OverflowException){
            rings.Clear();
            Debug.LogWarning("Could not read the mapped municipal outline: "+error.Message);
        }
    }

    public bool Contains(Vector2 point,float clearance=0)
    {
        if(Mathf.Abs(point.x)>halfX-clearance||Mathf.Abs(point.y)>halfZ-clearance)return false;
        bool inside=false;
        foreach(var ring in rings){
            for(int i=0,j=ring.Length-1;i<ring.Length;j=i++){
                var a=ring[j];var b=ring[i];
                if((a.y>point.y)!=(b.y>point.y)&&point.x<a.x+(b.x-a.x)*(point.y-a.y)/(b.y-a.y))inside=!inside;
                if(clearance>0&&(NearestOnEdge(point,a,b)-point).sqrMagnitude<clearance*clearance)return false;
            }
        }
        return inside;
    }

    internal RoadClipper MakeRoadClipper()=>new(rings,halfX,halfZ);

    // Use the same contours as the physical wall. Row bins keep repeated
    // street and snap tests local even on a detailed municipal outline.
    internal sealed class RoadClipper
    {
        readonly Dictionary<int,List<(Vector2 a,Vector2 b)>> rows=new();
        readonly List<float> cuts=new();
        readonly float halfX,halfZ;

        internal RoadClipper(IEnumerable<Vector2[]> rings,float halfX,float halfZ){
            this.halfX=halfX;this.halfZ=halfZ;
            foreach(var ring in rings)for(int i=0,j=ring.Length-1;i<ring.Length;j=i++){
                var a=ring[j];var b=ring[i];
                if(a.Equals(b))continue;
                for(int row=Row(Mathf.Min(a.y,b.y));row<=Row(Mathf.Max(a.y,b.y));row++){
                    if(!rows.TryGetValue(row,out var edges))rows[row]=edges=new();
                    edges.Add((a,b));
                }
            }
        }
        static int Row(float z)=>Mathf.FloorToInt(z/64);
        static double Cross(Vector2 a,Vector2 b)=>(double)a.x*b.y-(double)a.y*b.x;

        internal bool Contains(Vector2 p){
            if(Mathf.Abs(p.x)>=halfX||Mathf.Abs(p.y)>=halfZ||!rows.TryGetValue(Row(p.y),out var edges))return false;
            bool inside=false;
            foreach(var (a,b) in edges){
                var edge=b-a;
                if(p.x>=Mathf.Min(a.x,b.x)&&p.x<=Mathf.Max(a.x,b.x)&&
                    p.y>=Mathf.Min(a.y,b.y)&&p.y<=Mathf.Max(a.y,b.y)&&
                    Math.Abs(Cross(p-a,edge))<=.00001*edge.magnitude)return false;
                if((a.y>p.y)!=(b.y>p.y)&&p.x<a.x+(double)(p.y-a.y)*edge.x/edge.y)inside=!inside;
            }
            return inside;
        }

        internal bool Covers(Vector2 a,Vector2 b){
            return Contains(a)&&Contains(b)&&(a.Equals(b)||FindCuts(a,b)&&cuts.Count==2);
        }

        internal void Clip(Vector2 a,Vector2 b,List<(Vector2 a,Vector2 b)> spans){
            spans.Clear();
            float length=Vector2.Distance(a,b);
            if(length<.001f||!FindCuts(a,b))return;
            cuts.Sort();
            for(int i=1;i<cuts.Count;i++){
                float enter=cuts[i-1],leave=cuts[i];
                if(leave<=enter||!Contains(Vector2.LerpUnclamped(a,b,(enter+leave)*.5f)))continue;
                // Keep new dead ends slightly inside the wall and preserve the
                // exact saved coordinate of every unchanged shared road node.
                float inset=Mathf.Min(.05f/length,(leave-enter)*.25f);
                var start=enter==0&&Contains(a)?a:Vector2.LerpUnclamped(a,b,enter+inset);
                var end=leave==1&&Contains(b)?b:Vector2.LerpUnclamped(a,b,leave-inset);
                if(!start.Equals(end)&&Contains(start)&&Contains(end))spans.Add((start,end));
            }
        }

        bool FindCuts(Vector2 a,Vector2 b){
            cuts.Clear();
            float enter=0,leave=1;
            if(!ClipAxis(a.x+halfX,b.x+halfX,2*halfX,ref enter,ref leave)||
                !ClipAxis(a.y+halfZ,b.y+halfZ,2*halfZ,ref enter,ref leave)||enter>=leave)return false;
            cuts.Add(enter);cuts.Add(leave);
            var delta=b-a;
            var first=Vector2.LerpUnclamped(a,b,enter);var last=Vector2.LerpUnclamped(a,b,leave);
            float west=Mathf.Min(first.x,last.x),east=Mathf.Max(first.x,last.x);
            for(int row=Row(Mathf.Min(first.y,last.y));row<=Row(Mathf.Max(first.y,last.y));row++){
                if(!rows.TryGetValue(row,out var edges))continue;
                foreach(var (start,end) in edges){
                    if(Mathf.Max(start.x,end.x)<west||Mathf.Min(start.x,end.x)>east)continue;
                    var edge=end-start;var offset=start-a;
                    double cross=Cross(delta,edge);
                    if(Math.Abs(cross)<1e-10)continue;
                    double t=Cross(offset,edge)/cross,u=Cross(offset,delta)/cross;
                    if(t>enter&&t<leave&&u>=0&&u<=1){
                        float cut=(float)t;
                        if(cut>enter&&cut<leave)cuts.Add(cut);
                    }
                }
            }
            return true;
        }
    }

    static Vector2 NearestOnEdge(Vector2 point,Vector2 a,Vector2 b)
    {
        var delta=b-a;
        return a+delta*Mathf.Clamp01(Vector2.Dot(point-a,delta)/Mathf.Max(.001f,delta.sqrMagnitude));
    }

    public Vector2 ClosestEdge(Vector2 point)
    {
        Vector2 edge=point;
        float best=float.PositiveInfinity;
        foreach(var ring in rings)for(int i=0,j=ring.Length-1;i<ring.Length;j=i++){
            var candidate=NearestOnEdge(point,ring[j],ring[i]);
            float distance=(candidate-point).sqrMagnitude;
            if(distance<best){best=distance;edge=candidate;}
        }
        return edge;
    }

    public Vector2 KeepInside(Vector2 from,Vector2 to,float clearance)
    {
        if(Contains(to,clearance))return to;
        if(!Contains(from,clearance)){
            var edge=ClosestEdge(from);
            var inward=(edge-from).normalized;
            if(Contains(from))inward=-inward;
            var recovered=edge+inward*(clearance+.25f);
            return Contains(recovered,clearance)?recovered:from;
        }
        for(int i=0;i<12;i++){
            var middle=(from+to)*.5f;
            if(Contains(middle,clearance))from=middle;else to=middle;
        }
        return from;
    }

    void BuildWall(DistrictGround ground)
    {
        var vertices=new List<Vector3>();
        var faces=new List<int>();
        foreach(var ring in rings)for(int i=0,j=ring.Length-1;i<ring.Length;j=i++){
            var start=ring[j];var end=ring[i];
            var delta=end-start;
            int count=Mathf.Max(1,Mathf.CeilToInt(delta.magnitude/24));
            var offset=new Vector2(-delta.y,delta.x).normalized*.12f;
            for(int side=-1;side<=1;side+=2){
                for(int k=0;k<=count;k++){
                    var p=Vector2.Lerp(start,end,(float)k/count)+offset*side;
                    float level=ground.Height(p.x,p.y);
                    int a=vertices.Count-2;
                    vertices.Add(new Vector3(p.x,level-12,p.y));vertices.Add(new Vector3(p.x,level+120,p.y));
                    if(k==0)continue;
                    faces.Add(a);faces.Add(side==1?a+1:a+2);faces.Add(side==1?a+2:a+1);
                    faces.Add(a+2);faces.Add(side==1?a+1:a+3);faces.Add(side==1?a+3:a+1);
                }
            }
        }
        wall=new Mesh{name="Map boundary",indexFormat=IndexFormat.UInt32};
        wall.SetVertices(vertices);wall.SetTriangles(faces,0);
        var collider=gameObject.AddComponent<MeshCollider>();
        collider.sharedMesh=wall;WallCollider=collider;
    }

    Texture2D BakeDistanceField()
    {
        float extent=Mathf.Max(halfX,halfZ);
        int width=Mathf.Max(16,Mathf.RoundToInt(512*halfX/extent));
        int height=Mathf.Max(16,Mathf.RoundToInt(512*halfZ/extent));
        float dx=2*halfX/width,dz=2*halfZ/height,diagonal=Mathf.Sqrt(dx*dx+dz*dz);
        var covered=new bool[width*height];
        var crossings=new List<float>();
        for(int y=0;y<height;y++){
            float z=(y+.5f)*dz-halfZ;
            crossings.Clear();
            foreach(var ring in rings)for(int i=0,j=ring.Length-1;i<ring.Length;j=i++){
                var a=ring[j];var b=ring[i];
                if((a.y>z)!=(b.y>z))crossings.Add(a.x+(b.x-a.x)*(z-a.y)/(b.y-a.y));
            }
            crossings.Sort();
            for(int i=1;i<crossings.Count;i+=2){
                int first=Mathf.Clamp(Mathf.CeilToInt((crossings[i-1]+halfX)/dx-.5f),0,width);
                int last=Mathf.Clamp(Mathf.CeilToInt((crossings[i]+halfX)/dx-.5f),0,width);
                for(int x=first;x<last;x++)covered[y*width+x]=true;
            }
        }
        var distances=new float[covered.Length];
        for(int y=0;y<height;y++)for(int x=0;x<width;x++){
            int at=y*width+x;
            if(!covered[at])continue;
            distances[at]=Mathf.Min(Mathf.Min((x+.5f)*dx,(width-x-.5f)*dx),Mathf.Min((y+.5f)*dz,(height-y-.5f)*dz));
        }
        for(int y=0;y<height;y++)for(int x=0;x<width;x++){
            int at=y*width+x;
            if(x>0)distances[at]=Mathf.Min(distances[at],distances[at-1]+dx);
            if(y>0){
                distances[at]=Mathf.Min(distances[at],distances[at-width]+dz);
                if(x>0)distances[at]=Mathf.Min(distances[at],distances[at-width-1]+diagonal);
                if(x+1<width)distances[at]=Mathf.Min(distances[at],distances[at-width+1]+diagonal);
            }
        }
        for(int y=height-1;y>=0;y--)for(int x=width-1;x>=0;x--){
            int at=y*width+x;
            if(x+1<width)distances[at]=Mathf.Min(distances[at],distances[at+1]+dx);
            if(y+1<height){
                distances[at]=Mathf.Min(distances[at],distances[at+width]+dz);
                if(x>0)distances[at]=Mathf.Min(distances[at],distances[at+width-1]+diagonal);
                if(x+1<width)distances[at]=Mathf.Min(distances[at],distances[at+width+1]+diagonal);
            }
        }
        var pixels=new Color32[covered.Length];
        for(int i=0;i<pixels.Length;i++)pixels[i]=new Color32((byte)Mathf.RoundToInt(Mathf.Min(255,distances[i]*2)),0,0,255);
        var texture=new Texture2D(width,height,TextureFormat.RGBA32,false,true){name="Distance to map boundary",
            wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Bilinear};
        texture.SetPixels32(pixels);texture.Apply(false,true);
        return texture;
    }

    void OnDestroy()
    {
        if(wall)Destroy(wall);
        if(DistanceField)Destroy(DistanceField);
    }
}
