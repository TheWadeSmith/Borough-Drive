using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

// ONE WAY plates for cross streets and DO NOT ENTER at wrong-way entries, planned from the roads'
// recorded direction. Districts without that record receive none. Posts break away and replicate
// with the other street furniture. Every post shares one of two meshes and one instanced material.
public sealed class OneWaySigns : MonoBehaviour
{
    // Plates start above walking headroom.
    const float PlateBottom=2.2f,Atlas=512,PostHalf=.03f,MastSpacing=1.1f;
    static readonly Vector2 ArrowSize=new(.92f,.31f),BarSize=new(.76f,.76f);
    // Atlas cells in pixels from the top left, shared with MapSource/bake_one_way_signs.py.
    static readonly Rect Right=new(0,0,384,128),Left=new(0,128,384,128),Bar=new(0,256,256,256),Metal=new(432,432,32,32);

    public sealed class Post{
        public OneWayPlan.Kind kind;
        public Vector2 junction,travel;
        public GameObject root;
    }
    public readonly List<Post> posts=new();
    public int Planned {get;private set;}
    Material material;
    Mesh arrow,bar;

    void OnDestroy(){
        if(arrow)Destroy(arrow);
        if(bar)Destroy(bar);
    }
    public void Build(DistrictSession session,DistrictFurniture furniture){
        var map=session.Map;
        var graph=new StreetGraph(map.roads);
        var sites=OneWayPlan.Make(graph);
        // Streamed town sections lie outside the district rectangle and come and go.
        sites.RemoveAll(s=>Mathf.Abs(s.junction.x)>map.halfX-3||Mathf.Abs(s.junction.y)>map.halfZ-3);
        Planned=sites.Count;
        if(sites.Count==0)return;
        // A saved material keeps the instancing shader variant in player builds.
        material=Resources.Load<Material>("OneWaySignFace");
        arrow=MakeMesh("One way sign",ArrowSize,Right,Left);
        bar=MakeMesh("Do not enter sign",BarSize,Bar,Metal);
        float keep=map.drivingSide=="left"?-1:1;
        // Signal, stop and yield masts arrive with traffic. Their mapped spots stay reserved.
        var routes=session.Location.Load<TextAsset>("TrafficRoutes");
        var traffic=JsonUtility.FromJson<CircuitSet>(routes.text);
        var mounts=new List<Vector2>();
        foreach(var control in traffic.controls??System.Array.Empty<RoadControl>())mounts.Add(control.VisualPole);
        foreach(var sign in traffic.speedSigns??System.Array.Empty<SpeedLimitSign>())
            if(TrafficSignals.ValidSpeedSign(sign,map))mounts.Add(new Vector2(sign.x,sign.z));
        // A locally obstructed post still owns its index on both peers.
        int first=furniture.ReserveRoadFixtures(sites.Count);
        for(int i=0;i<sites.Count;i++){
            var site=sites[i];
            // Dual carriageways meet at several points. One sign serves the same entry.
            if(posts.Exists(p=>p.kind==site.kind&&Vector2.Dot(p.travel,site.travel)>.75f&&(p.junction-site.junction).sqrMagnitude<14*14))continue;
            if(Place(session,furniture,graph,site,keep,mounts,first+i))Physics.SyncTransforms();
        }
        Debug.Log($"One-way signs {session.DistrictName}: {posts.FindAll(p=>p.kind==OneWayPlan.Kind.OneWay).Count} one way, "+
            $"{posts.FindAll(p=>p.kind==OneWayPlan.Kind.DoNotEnter).Count} do not enter, from {Planned} planned sites.");
    }
    // Nearest clear spot: step into the arm past the cross street, then out from its curb.
    bool Place(DistrictSession session,DistrictFurniture furniture,StreetGraph graph,OneWayPlan.Site site,float keep,List<Vector2> mounts,int id){
        bool entry=site.kind==OneWayPlan.Kind.DoNotEnter;
        var size=entry?BarSize:ArrowSize;
        float reach=OneWayPlan.Length(site.arm);
        foreach(float setback in new[]{1.2f,2.6f,4.2f,6.5f,9f}){
            float distance=site.crossHalf+setback;
            if(distance>reach)break;
            var centre=OneWayPlan.Along(site.arm,distance,out var into);
            var travel=entry?-into:Vector2.Dot(into,site.travel)<0?-into:into;
            // First the side a driver keeps to, heading into the arm.
            var kerbSide=new Vector2(into.y,-into.x)*keep;
            foreach(float side in new[]{1f,-1f})foreach(float margin in new[]{.75f,1.4f,2.2f,3.1f}){
                var at=centre+kerbSide*(side*(site.roadHalf+margin));
                if(Mathf.Abs(at.x)>session.Map.halfX-2||Mathf.Abs(at.y)>session.Map.halfZ-2)continue;
                if(mounts.Exists(m=>(m-at).sqrMagnitude<MastSpacing*MastSpacing))continue;
                // The bar faces the junction. Arrow plates run along the street they describe.
                var facing=entry?Quaternion.LookRotation(new Vector3(into.x,0,into.y))
                    :Quaternion.LookRotation(Vector3.Cross(new Vector3(travel.x,0,travel.y),Vector3.up));
                var plate=new Bounds(new Vector3(0,PlateBottom+size.y*.5f,entry?-.045f:0),new Vector3(size.x,size.y,.08f));
                if(!StreetFurnitureClearance.PostFits(session.Fixtures,at,centre,into,plate,facing,out float floor))continue;
                if(OneWayPlan.Misleads(graph,site,at,travel))continue;
                var root=Create(entry,new Vector3(at.x,floor,at.y),facing,plate);
                furniture.AddSignPost(root,id);
                posts.Add(new Post{kind=site.kind,junction=site.junction,travel=site.travel,root=root});
                return true;
            }
        }
        return false;
    }
    GameObject Create(bool entry,Vector3 at,Quaternion facing,Bounds plate){
        var root=new GameObject(entry?"Do not enter sign":"One way sign");
        root.transform.SetParent(transform,false);root.transform.SetPositionAndRotation(at,facing);
        root.AddComponent<MeshFilter>().sharedMesh=entry?bar:arrow;
        root.AddComponent<MeshRenderer>().sharedMaterial=material;
        var mast=root.AddComponent<BoxCollider>();
        mast.center=Vector3.up*(PlateBottom*.5f);mast.size=new Vector3(PostHalf*2,PlateBottom,PostHalf*2);
        var face=root.AddComponent<BoxCollider>();face.center=plate.center;face.size=plate.size;
        root.AddComponent<SignMount>();
        SignMount.CarvePost(root);
        return root;
    }
    // A post along the origin with one printed plate. 'back' is the artwork on the far face.
    static Mesh MakeMesh(string name,Vector2 size,Rect front,Rect back){
        var verts=new List<Vector3>();var uv=new List<Vector2>();var indices=new List<int>();
        void Quad(Vector3 bl,Vector3 tl,Vector3 tr,Vector3 br,Rect cell){
            int i=verts.Count;verts.AddRange(new[]{bl,tl,tr,br});
            float left=(cell.xMin+1)/Atlas,right=(cell.xMax-1)/Atlas,top=1-(cell.yMin+1)/Atlas,bottom=1-(cell.yMax-1)/Atlas;
            uv.AddRange(new[]{new Vector2(left,bottom),new Vector2(left,top),new Vector2(right,top),new Vector2(right,bottom)});
            indices.AddRange(new[]{i,i+1,i+2,i,i+2,i+3});
        }
        void Box(Vector3 c,Vector3 half,Rect near,Rect far){
            Vector3 P(int x,int y,int z)=>c+Vector3.Scale(half,new Vector3(x,y,z));
            Quad(P(-1,-1,-1),P(-1,1,-1),P(1,1,-1),P(1,-1,-1),near);
            Quad(P(1,-1,1),P(1,1,1),P(-1,1,1),P(-1,-1,1),far);
            Quad(P(-1,1,-1),P(-1,1,1),P(1,1,1),P(1,1,-1),Metal);
            Quad(P(-1,-1,1),P(-1,-1,-1),P(1,-1,-1),P(1,-1,1),Metal);
            Quad(P(1,-1,-1),P(1,1,-1),P(1,1,1),P(1,-1,1),Metal);
            Quad(P(-1,-1,1),P(-1,1,1),P(-1,1,-1),P(-1,-1,-1),Metal);
        }
        // The bar plate hangs on the front of its post. Arrow plates wrap theirs to show both faces.
        bool hung=back==Metal;
        float mastTop=PlateBottom+size.y*.5f;
        Box(Vector3.up*(mastTop*.5f),new Vector3(PostHalf,mastTop*.5f,PostHalf),Metal,Metal);
        Box(new Vector3(0,mastTop,hung?-PostHalf-.014f:0),new Vector3(size.x*.5f,size.y*.5f,hung?.012f:PostHalf+.006f),front,back);
        var mesh=new Mesh{name=name};mesh.SetVertices(verts);mesh.SetTriangles(indices,0);mesh.SetUVs(0,uv);mesh.RecalculateNormals();mesh.RecalculateBounds();
        return mesh;
    }
}

// A light sheet-metal post. It gives way at the speed that breaks it as street furniture.
public sealed class SignMount : MonoBehaviour, IShearingMount
{
    const float Mass=14;
    internal static void CarvePost(GameObject root,float width=.2f){
        // Attach to the fracture root so a broken or unloaded post releases its space.
        var obstacle=root.AddComponent<NavMeshObstacle>();obstacle.shape=NavMeshObstacleShape.Box;
        obstacle.center=Vector3.up;obstacle.size=new Vector3(width,2,width);obstacle.carving=true;
    }
    public float Threshold=>4.6f;
    public float ResidualSpeed(float closing,float carMass)=>BreakawayPole.Residual(closing,Threshold,carMass,Mass);
}
