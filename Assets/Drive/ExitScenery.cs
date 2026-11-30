using System.Collections.Generic;
using UnityEngine;

// Visual continuations outside the surveyed and drivable district.
public sealed class ExitScenery : MonoBehaviour
{
    public readonly Vector4[] Portals=new Vector4[6];
    public int Count {get;private set;}
    public int UrbanCount {get;private set;}
    readonly List<Vector3> vertices=new();
    readonly List<Vector2> uvs=new();
    readonly List<Color> colors=new();
    readonly List<int> indices=new();
    Mesh mesh;
    Mesh leaves;
    readonly List<Bounds> crowns=new();
    Vector3 origin,forward,right;
    DistrictGround ground;
    float curve,rise,edgeShear,surfaceHeight;
    struct Site {public Vector2 at,dir,normal;public float width,score;}

    public void Build(DistrictData map,Material streetSurface,Material foliage)
    {
        if(!streetSurface)return;
        ground=map.ground;
        var sites=new List<Site>();
        var spawn=new Vector2(map.spawn[0],map.spawn[1]);
        foreach(var road in map.roads){
            var points=road.points;
            if(points==null||points.Length<2)continue;
            bool Inside(Vector2 p)=>Mathf.Abs(p.x)<map.halfX-.02f&&Mathf.Abs(p.y)<map.halfZ-.02f;
            for(int j=1;j<points.Length;j++){
                var a=points[j-1];var b=points[j];
                if(Inside(a)==Inside(b))continue;
                if(!Inside(a))(a,b)=(b,a);
                var dir=(b-a).normalized;
                float tx=Mathf.Abs(dir.x)<.0001f?float.MaxValue:(map.halfX-Mathf.Sign(dir.x)*a.x)/Mathf.Abs(dir.x);
                float tz=Mathf.Abs(dir.y)<.0001f?float.MaxValue:(map.halfZ-Mathf.Sign(dir.y)*a.y)/Mathf.Abs(dir.y);
                var normal=tx<tz?new Vector2(Mathf.Sign(dir.x),0):new Vector2(0,Mathf.Sign(dir.y));
                float outward=Vector2.Dot(dir,normal);
                if(outward<.60f)continue;
                var at=a+dir*Mathf.Min(tx,tz);
                float width=road.widthMetres>2?Mathf.Clamp(road.widthMetres,4,19):7;
                float mainStreet=string.IsNullOrEmpty(road.name)||road.name=="Service lane"?0:8;
                sites.Add(new Site{at=at,normal=normal,dir=dir,width=width,
                    score=mainStreet+width*.7f+outward*5-Vector2.Distance(spawn,at)*.024f});
            }
        }
        sites.Sort((a,b)=>b.score.CompareTo(a.score));
        foreach(var site in sites){
            bool crowded=false;
            for(int i=0;i<Count;i++)crowded|=Vector2.Distance(site.at,new Vector2(Portals[i].x,Portals[i].y))<86;
            if(crowded)continue;
            Portals[Count]=new Vector4(site.at.x,site.at.y,site.dir.x,site.dir.y);
            forward=new Vector3(site.dir.x,0,site.dir.y);
            right=Vector3.Cross(Vector3.up,forward);
            origin=new Vector3(site.at.x,ground.Height(site.at.x,site.at.y),site.at.y);
            var boundaryNormal=new Vector3(site.normal.x,0,site.normal.y);
            edgeShear=Vector3.Dot(right,boundaryNormal)/Vector3.Dot(forward,boundaryNormal);
            var inside=origin-forward*5;
            inside.y=ground.Height(inside.x,inside.z);
            surfaceHeight=-.025f;
            if(Physics.Raycast(inside+Vector3.up*1.4f,Vector3.down,out var hit,3,1)&&hit.collider.name.StartsWith("Road bed"))
                surfaceHeight=hit.point.y-inside.y;
            float tallest=0;int builtFronts=0;
            for(int side=-1;side<=1;side+=2){
                for(int d=8;d<=28;d+=10){
                    var p=inside-forward*d+right*side*(site.width*.5f+7);
                    if(Physics.Raycast(p+Vector3.up*100,Vector3.down,out var roof,102,1)){
                        float height=roof.point.y-origin.y;
                        tallest=Mathf.Max(tallest,height);
                        if(height>8)builtFronts++;
                    }
                }
            }
            bool urban=tallest>=15||builtFronts>=3;
            if(urban)UrbanCount++;
            curve=(Count%2==0?1:-1)*.010f;
            float approachSlope=(origin.y-inside.y)/5;
            rise=Mathf.Clamp(approachSlope+(urban?0:.023f),-.08f,.09f);
            Road(site.width,urban,foliage);
            if(++Count==Portals.Length)break;
        }
        if(Count==0)return;
        var go=new GameObject("Distant street continuations");
        go.transform.SetParent(transform,false);
        mesh=new Mesh{name="District exit scenery"};mesh.SetVertices(vertices);mesh.SetColors(colors);
        mesh.SetUVs(0,uvs);mesh.SetTriangles(indices,0);mesh.RecalculateNormals();mesh.RecalculateBounds();
        go.AddComponent<MeshFilter>().sharedMesh=mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial=streetSurface;
        if(foliage&&crowns.Count>0){
            var trees=new GameObject("Trees beyond the district");trees.transform.SetParent(go.transform,false);
            leaves=StreetTrees.Canopies("Distant roadside trees",crowns,false);
            trees.AddComponent<MeshFilter>().sharedMesh=leaves;
            trees.AddComponent<MeshRenderer>().sharedMaterial=foliage;
        }
        vertices.Clear();colors.Clear();uvs.Clear();indices.Clear();
    }
    Vector3 Point(float x,float y,float z){
        float turn=Mathf.Max(0,z-4);
        var seam=origin+right*x-forward*(x*edgeShear);
        var p=seam+forward*z+right*(curve*turn*turn);
        p.y=ground.Height(seam.x,seam.z)+surfaceHeight+y+z*rise;
        return p;
    }
    void Face(Vector3 a,Vector3 b,Vector3 c,Vector3 d,Color color,int surface=0,Vector3 outward=default){
        int k=vertices.Count;
        vertices.Add(a);vertices.Add(b);vertices.Add(c);vertices.Add(d);
        color.a=surface/255f;
        for(int i=0;i<4;i++)colors.Add(color);
        if(surface==1||surface==3){
            float w=Mathf.Max(1,Mathf.Round(Vector3.Distance(a,b)/2.85f))*2.85f,h=Vector3.Distance(a,d);
            uvs.Add(Vector2.zero);uvs.Add(new Vector2(w,0));uvs.Add(new Vector2(w,h));uvs.Add(new Vector2(0,h));
        }else for(int i=k;i<k+4;i++)uvs.Add(new Vector2(vertices[i].x,vertices[i].z));
        bool reverse=Vector3.Dot(Vector3.Cross(b-a,c-a),outward)<0;
        indices.Add(k);indices.Add(reverse?k+2:k+1);indices.Add(reverse?k+1:k+2);
        indices.Add(k);indices.Add(reverse?k+3:k+2);indices.Add(reverse?k+2:k+3);
    }
    void Road(float width,bool urban,bool useFoliage){
        float half=width*.5f;
        var road=(Color)new Color32(86,93,97,255);
        var verge=urban?new Color(.40f,.38f,.34f):new Color(.30f,.34f,.23f);
        for(int z=0;z<68;z+=4){
            void Strip(float l,float r,float y,Color color,int surface=0)=>Face(Point(l,y,z),Point(l,y,z+4),Point(r,y,z+4),Point(r,y,z),color,surface,Vector3.up);
            Strip(-56,56,-.14f,verge,urban?5:6);Strip(-half,half,.015f,road,4);
            for(int side=-1;side<=1;side+=2){
                float curb=half*side;
                Strip(curb,curb+side*(urban?2.6f:1.1f),.065f,verge,urban?5:6);
            }
            if(z%8==4)Strip(-.055f,.055f,.035f,new Color(.68f,.61f,.39f));
        }
        for(int i=0;i<5;i++){
            for(int side=-1;side<=1;side+=2){
                float z=8+i*11+(side>0?3:0);
                float x=side*(half+4.5f+i%2);
                if(urban){
                    float h=9+((i+side+3)%4)*4.2f;
                    var wall=new Color(.51f-i%3*.046f,.46f-i%2*.05f,.39f+i%2*.025f);
                    var a=Point(x,0,z);var b=Point(x,0,z+9);var c=b+right*side*9;var d=a+right*side*9;
                    var up=Vector3.up*h;
                    int facade=(i+side+1)%3==0?3:1;
                    Face(a,b,b+up,a+up,wall,facade,-side*right);
                    Face(d,a,a+up,d+up,wall,facade,-forward);
                    Face(b,c,c+up,b+up,wall,facade,forward);
                    Face(a+up,b+up,c+up,d+up,wall*.78f,0,Vector3.up);
                }else{
                    var center=Point(x+side*1.8f,0,z);
                    for(int k=0;k<5;k++){
                        Vector3 Bark(int j)=>center+.22f*(right*Mathf.Cos(j*2*Mathf.PI/5)+forward*Mathf.Sin(j*2*Mathf.PI/5));
                        var a=Bark(k);var b=Bark(k+1);var up=Vector3.up*4;
                        Face(a,b,b+up,a+up,new Color(.28f,.23f,.17f),22,a-center);
                    }
                    float size=2.3f+(i%3)*.45f;
                    if(useFoliage){crowns.Add(new Bounds(center+Vector3.up*4.9f,new Vector3(size*2,4.8f+i%2,size*2)));continue;}
                    var green=new Color(.19f+.021f*i,.32f+.013f*i,.20f);
                    for(int n=0;n<8;n++){
                        Vector3 Ring(int j,float radius,float height)=>center+Vector3.up*height+(right*Mathf.Cos(j*Mathf.PI/4)+forward*Mathf.Sin(j*Mathf.PI/4))*radius;
                        var radial=Ring(n,size,0)-center;
                        Face(Ring(n,.7f*size,2.6f),Ring(n+1,.7f*size,2.6f),Ring(n+1,size,4.5f),Ring(n,size,4.5f),green*.9f,0,radial);
                        Face(Ring(n,size,4.5f),Ring(n+1,size,4.5f),Ring(n+1,.26f*size,6.6f+i%2),Ring(n,.26f*size,6.6f+i%2),green,0,radial);
                    }
                }
            }
        }
    }
    void OnDestroy(){if(mesh)Destroy(mesh);if(leaves)Destroy(leaves);}
}
