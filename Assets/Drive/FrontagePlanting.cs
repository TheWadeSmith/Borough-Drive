using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

// Shopkeepers' tubs sit against the frontage, between doors. Keep the public walking line clear.
public sealed class FrontagePlanting : MonoBehaviour
{
    Mesh vessel;
    public int Count {get;private set;}
    public void Build(DistrictSession session,Material street){
        var map=session.Map;var kit=CityAssetSet.Current;
        if(map.shopSigns==null||!kit.gaiaShrub||!kit.gaiaLeaves||!street)return;
        bool london=DistrictLandscape.IsLondon(session);
        bool brick=map.streetscape?.BrickFrontages??(session.Location.id=="frederick");
        vessel=Vessel(london?8:brick?18:12,london?new Color32(60,77,68,255):brick?new Color32(166,101,72,255):new Color32(100,104,101,255));
        var sites=new List<Vector2>();var random=new System.Random(281);
        foreach(var shop in map.shopSigns){
            if(sites.Count>=90)break;
            var across=new Vector2(shop.nx,shop.nz).normalized;
            if(across.sqrMagnitude<.9f)continue;
            var along=new Vector2(-across.y,across.x);
            float offset=Mathf.Clamp(shop.w*.55f+.72f,1.65f,3.8f);
            foreach(float side in new[]{1f,-1f}){
                var place=new Vector2(shop.x,shop.z)+across*.86f+along*(side*offset);
                if(session.GraphicsOptions.LandmarkAt(place,.75f))continue;
                if(sites.Exists(other=>(other-place).sqrMagnitude<(brick?195:310)))continue;
                if(System.Array.Exists(map.signs,sign=>(place-new Vector2(sign.x,sign.z)).sqrMagnitude<29))continue;
                if(!CrossingApproaches.OnWalk(map.ground,place,out var floor)||
                   !CrossingApproaches.OnWalk(map.ground,place+across*2.05f,out _)||
                   !CrossingApproaches.OnWalk(map.ground,place+along*.48f,out _)||
                   !CrossingApproaches.OnWalk(map.ground,place-along*.48f,out _))continue;
                if(Physics.CheckBox(floor.point+Vector3.up*.58f,new Vector3(.48f,.40f,.48f),Quaternion.identity,1,QueryTriggerInteraction.Ignore))continue;
                var rot=Quaternion.Euler(0,(float)random.NextDouble()*360,0);
                float size=.87f+(float)random.NextDouble()*.20f;
                var pot=new GameObject("Street planter");pot.transform.SetParent(transform,false);
                pot.transform.SetPositionAndRotation(floor.point-Vector3.up*.025f,rot);pot.transform.localScale=Vector3.one*size;
                pot.AddComponent<MeshFilter>().sharedMesh=vessel;
                pot.AddComponent<MeshRenderer>().sharedMaterial=street;
                var col=pot.AddComponent<CapsuleCollider>();col.radius=.38f;col.height=.76f;col.center=Vector3.up*.36f;
                var avoid=pot.AddComponent<NavMeshObstacle>();avoid.shape=NavMeshObstacleShape.Capsule;avoid.radius=.38f;avoid.height=.76f;avoid.center=col.center;
                var plant=DistrictLandscape.Fit(kit.gaiaShrub,pot.transform,Vector3.up*.55f,Quaternion.identity,
                    new Vector3(.83f,brick?.56f:.73f,.82f),false);
                if(plant)foreach(var renderer in plant.GetComponentsInChildren<MeshRenderer>())renderer.sharedMaterial=kit.gaiaLeaves;
                sites.Add(place);break;
            }
        }
        Count=sites.Count;
    }
    static Mesh Vessel(int sides,Color32 finish){
        var vertices=new List<Vector3>();var colors=new List<Color32>();var uv=new List<Vector2>();var triangles=new List<int>();
        // Foot, tapered side, raised lip, recessed dark soil.
        Vector2[] profile={new(.265f,0),new(.275f,.07f),new(.33f,.10f),new(.385f,.50f),new(.415f,.515f),new(.415f,.575f),new(.348f,.575f),new(.335f,.532f),new(0,.532f)};
        for(int ring=0;ring<profile.Length-1;ring++)for(int i=0;i<sides;i++){
            int at=vertices.Count;
            void Point(int k,int j){
                float a=2*Mathf.PI*j/sides;var p=profile[k];
                var pt=new Vector3(p.x*Mathf.Cos(a),p.y,p.x*Mathf.Sin(a));vertices.Add(pt);uv.Add(new Vector2(a*.4f,p.y));
                Color32 color=ring>=6?new Color32(77,65,49,0):finish;color.a=0;colors.Add(color);
            }
            Point(ring,i);Point(ring+1,i);Point(ring+1,i+1);Point(ring,i+1);
            triangles.AddRange(new[]{at,at+1,at+2,at,at+2,at+3});
        }
        var mesh=new Mesh{name="Tapered street planter"};mesh.SetVertices(vertices);mesh.SetColors(colors);mesh.SetUVs(0,uv);mesh.SetTriangles(triangles,0);mesh.RecalculateNormals();return mesh;
    }
    void OnDestroy(){if(vessel)Destroy(vessel);}
}