using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

static class CurbFurniture
{
    static readonly Color enamel=new Color32(53,78,80,255),trim=new Color32(162,171,163,255),paper=new Color32(218,211,182,255);
    static Material paint;
    static Mesh cube;
    public static void Place(DistrictFurniture furniture,DistrictSession session,GameObject geo){
        var map=session.Map;
        bool london=(session.Region+" "+session.DistrictName).Contains("London",System.StringComparison.OrdinalIgnoreCase)||session.DistrictName.Contains("Piccadilly");
        bool downtown=london||session.MapId<=1||System.Array.Exists(map.streetObjects??System.Array.Empty<StreetObject>(),s=>s.kind=="subway entrance"||s.kind=="newsstand"||s.kind=="ticket kiosk");
        var placed=new List<Vector3>();
        int segment=0;
        foreach(var road in map.roads){
            for(int i=1;i<road.points.Length;i++,segment++){
                if(placed.Count>=(downtown?26:12))return;
                var a=road.points[i-1];var edge=road.points[i]-a;
                if(edge.magnitude<14||road.widthMetres>0&&road.widthMetres<3)continue;
                var mid=a+edge*.5f;var side=new Vector2(-edge.y,edge.x).normalized;
                string kind=placed.Count%7==0&&downtown?(london?"telephone booth":"telephone kiosk"):
                    placed.Count%4==1&&downtown?"newsstand":"litter bin";
                bool bin=kind=="litter bin";
                float radius=bin?.43f:kind=="newsstand"?1.02f:.71f;
                for(int flank=0;flank<2;flank++){
                    var outward=((segment+flank)%2==0?1:-1)*side;
                    bool added=false;
                    float first=road.widthMetres>0?road.widthMetres*.5f+.65f:2.5f;
                    float last=road.widthMetres>0?first+3.4f:15;
                    for(float offset=first;offset<=last;offset+=.65f){
                        var pos=mid+outward*offset;
                        if(Mathf.Abs(pos.x)>map.halfX-7||Mathf.Abs(pos.y)>map.halfZ-7)continue;
                        float y=map.ground.Height(pos.x,pos.y);
                        if(!Physics.Raycast(new Vector3(pos.x,y+3,pos.y),Vector3.down,out var floor,4,1,QueryTriggerInteraction.Ignore)||
                            !floor.collider.transform.IsChildOf(geo.transform)||!floor.collider.name.StartsWith("Sidewalks")||floor.normal.y<.96f)continue;
                        var ground=floor.point;
                        float spacing=downtown?36:55;
                        if(placed.Exists(p=>(p-ground).sqrMagnitude<spacing*spacing)||MappedNearby(map,ground,radius))continue;
                        var facing=Quaternion.LookRotation(new Vector3(-outward.x,0,-outward.y));
                        bool blocked=false;
                        foreach(var obstacle in Physics.OverlapBox(ground+Vector3.up*1.24f,new Vector3(radius,1.12f,radius+.22f),facing,1,QueryTriggerInteraction.Ignore))
                            if(obstacle.transform.IsChildOf(geo.transform)){blocked=true;break;}
                        // Check both edges to keep the entire footprint off the carriageway.
                        for(int end=-1;end<=1&&!blocked;end+=2){
                            var from=ground+new Vector3(outward.x,0,outward.y)*(radius*end)+Vector3.up*.6f;
                            blocked=!Physics.Raycast(from,Vector3.down,out var rim,1,1,QueryTriggerInteraction.Ignore)||!rim.collider.name.StartsWith("Sidewalks");
                        }
                        if(blocked)continue;
                        var prop=Create(kind,london,furniture.transform,ground,facing);
                        if(!StreetFurnitureClearance.Fits(furniture,prop,true))continue;
                        var obstacleNav=prop.AddComponent<NavMeshObstacle>();obstacleNav.carving=true;obstacleNav.center=Vector3.up*.65f;obstacleNav.size=new Vector3(radius*1.8f,1.3f,radius*1.8f);
                        furniture.AddProp(prop,kind,placed.Count);placed.Add(ground);added=true;break;
                    }
                    if(added)break;
                }
            }
        }
    }
    static bool MappedNearby(DistrictData map,Vector3 point,float radius){
        if(map.streetObjects!=null)foreach(var item in map.streetObjects){
            float dx=point.x-item.x,dz=point.z-item.z;
            if(dx*dx+dz*dz<(radius+3)*(radius+3))return true;
        }
        return false;
    }
    static GameObject Create(string kind,bool london,Transform parent,Vector3 at,Quaternion facing){
        if(kind=="litter bin"&&CityAssetSet.Current.curbBin){
            var bin=Object.Instantiate(CityAssetSet.Current.curbBin,at,facing,parent);bin.name="Sidewalk litter bin";
            bin.transform.localScale=Vector3.one*.8f;return bin;
        }
        var go=new GameObject(kind);go.transform.SetParent(parent,false);go.transform.SetPositionAndRotation(at,facing);
        var vertices=new List<Vector3>();var normals=new List<Vector3>();var colors=new List<Color32>();var indices=new List<int>();
        if(!cube){var template=GameObject.CreatePrimitive(PrimitiveType.Cube);cube=template.GetComponent<MeshFilter>().sharedMesh;template.SetActive(false);Object.Destroy(template);}
        var corners=cube.vertices;var cubeNormals=cube.normals;var faces=cube.triangles;
        void Box(float x,float y,float z,float w,float h,float d,Color tone){
            int offset=vertices.Count;
            for(int i=0;i<corners.Length;i++){
                vertices.Add(new Vector3(x+corners[i].x*w,y+corners[i].y*h,z+corners[i].z*d));
                normals.Add(cubeNormals[i]);colors.Add(tone);
            }
            foreach(var f in faces)indices.Add(offset+f);
        }
        void Label(string value,Vector3 center,float width){
            var label=new GameObject(value);label.transform.SetParent(go.transform,false);label.transform.localPosition=center;
            label.transform.localRotation=Quaternion.Euler(0,180,0);
            var t=label.AddComponent<TextMesh>();t.text=value;t.fontSize=48;t.characterSize=.06f;t.anchor=TextAnchor.MiddleCenter;t.alignment=TextAlignment.Center;t.color=paper;
            var m=WorldLettering.Bind(t);
            float measured=m.localBounds.size.x;if(measured>.001f)label.transform.localScale=Vector3.one*(width/measured);
        }
        Vector3 size;
        if(kind=="newsstand"){
            size=new Vector3(1.62f,2.08f,.88f);
            Box(0,.50f,0,1.5f,1,.76f,enamel);Box(0,1.44f,-.34f,1.48f,.89f,.08f,trim);
            foreach(float x in new[]{-.71f,.71f})Box(x,1.47f,.31f,.06f,.96f,.06f,enamel);
            Box(0,1.99f,0,1.64f,.18f,.94f,enamel);Label("DAILY PRESS",new Vector3(0,1.99f,.49f),1.13f);
            Box(0,1.02f,.12f,1.63f,.08f,.82f,trim);
            for(int k=0;k<5;k++){
                float x=-.55f+k*.27f;Box(x,1.10f,.23f,.22f,.08f,.28f,paper);
                Box(x,1.42f,-.28f,.22f,.31f,.03f,k%2==0?paper:new Color32(164,106,71,255));
                Box(x,1.49f,-.258f,.17f,.023f,.014f,enamel);
                Box(x-.032f,1.42f,-.252f,.08f,.075f,.009f,k%2==0?enamel:trim);
                for(int row=0;row<3;row++)Box(x+.056f,1.445f-.024f*row,-.250f,.064f,.008f,.007f,enamel);
                for(int row=0;row<2;row++)Box(x,1.35f-.021f*row,-.250f,.18f,.007f,.007f,enamel);
                Box(x,1.145f,.18f,.14f,.009f,.055f,enamel);
                for(int row=0;row<3;row++)Box(x,1.145f,.245f+row*.024f,.16f,.008f,.007f,trim);
            }
        }else{
            size=new Vector3(.88f,2.19f,.78f);Color frame=london?new Color32(147,42,40,255):enamel;
            Box(0,.065f,0,.86f,.13f,.77f,trim);Box(0,1.07f,-.32f,.78f,1.96f,.08f,frame);
            foreach(float x in new[]{-.39f,.39f}){
                Box(x,1.07f,london?.30f:.08f,.07f,2.07f,.07f,frame);
                Box(x,1.13f,-.09f,.045f,.87f,.44f,trim);
                if(london)for(int row=0;row<5;row++)Box(x,.48f+row*.32f,0,.057f,.035f,.65f,frame);
            }
            Box(0,2.09f,0,.91f,.19f,.82f,frame);Label(london?"TELEPHONE":"PHONE",new Vector3(0,2.09f,.417f),.67f);
            Box(0,1.27f,-.17f,.43f,.63f,.19f,trim);Box(.05f,1.41f,-.065f,.15f,.09f,.025f,enamel);
            Box(-.14f,1.27f,-.043f,.06f,.25f,.06f,enamel);
            for(int r=0;r<4;r++)for(int c=0;c<3;c++)Box(c*.047f,1.27f-r*.049f,-.065f,.034f,.027f,.035f,enamel);
        }
        var mesh=new Mesh{name=kind};mesh.SetVertices(vertices);mesh.SetNormals(normals);mesh.SetColors(colors);mesh.SetTriangles(indices,0);
        go.AddComponent<MeshFilter>().sharedMesh=mesh;
        go.AddComponent<OwnedFurnitureMesh>().mesh=mesh;
        if(!paint)paint=new Material(Resources.Load<Shader>("CurbEnamel"));
        go.AddComponent<MeshRenderer>().sharedMaterial=paint;
        var box=go.AddComponent<BoxCollider>();box.size=size;box.center=Vector3.up*(size.y*.5f);return go;
    }
}
public sealed class OwnedFurnitureMesh:MonoBehaviour
{
    public Mesh mesh;
    void OnDestroy(){if(mesh)Destroy(mesh);}
}
