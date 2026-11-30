using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// Flush rings keep the trunk opening visible against paved ground. Batch all
// wells into one static draw and keep the existing walk and traffic surfaces.
public sealed class PavementTreeWells : MonoBehaviour
{
    Mesh geometry;
    public int Count {get;private set;}
    public void Build(DistrictData map,Material street){
        if(map.treeLocations==null||!street)return;
        var positions=new List<Vector3>();var colors=new List<Color32>();var indices=new List<int>();var normals=new List<Vector3>();
        var soil=new Color32(75,65,51,0);var iron=new Color32(89,94,88,0);var edge=new Color32(116,115,103,0);
        var centres=new HashSet<Vector2Int>();
        foreach(var tree in map.treeLocations){
            var site=new Vector2(tree.x,tree.z);
            if(!centres.Add(Vector2Int.RoundToInt(site)))continue;
            // Sample away from the solid trunk and verify the entire opening is on the same pavement.
            const float radius=.71f;
            if(!CrossingApproaches.OnWalk(map.ground,site+Vector2.right*radius,out var floor))continue;
            bool fits=true;var normal=floor.normal;
            if(normal.y<.94f)continue;
            for(int k=1;k<8;k++){
                float angle=k*Mathf.PI/4;
                var sample=site+new Vector2(Mathf.Cos(angle),Mathf.Sin(angle))*radius;
                if(!CrossingApproaches.OnWalk(map.ground,sample,out var hit)||Mathf.Abs(Vector3.Dot(normal,hit.point-floor.point))>.014f){fits=false;break;}
            }
            if(!fits)continue;
            Vector3 Point(float distance,float angle,float lift){
                float x=site.x+distance*Mathf.Cos(angle),z=site.y+distance*Mathf.Sin(angle);
                return new Vector3(x,floor.point.y+(normal.x*(floor.point.x-x)+normal.z*(floor.point.z-z))/normal.y+lift,z);
            }
            void Band(float inner,float outer,float a,float b,float h,Color32 color){
                int start=positions.Count;
                positions.Add(Point(inner,a,h));positions.Add(Point(inner,b,h));positions.Add(Point(outer,b,h));positions.Add(Point(outer,a,h));
                for(int n=0;n<4;n++){colors.Add(color);normals.Add(normal);}
                indices.Add(start);indices.Add(start+1);indices.Add(start+2);
                indices.Add(start);indices.Add(start+2);indices.Add(start+3);
            }
            for(int j=0;j<20;j++){
                float a=j*Mathf.PI/10,b=(j+1)*Mathf.PI/10;
                Band(.01f,.71f,a,b,.019f,soil);
                Band(.22f,.26f,a,b,.024f,iron);Band(.47f,.50f,a,b,.024f,iron);
                Band(.655f,.71f,a,b,.026f,edge);
                Band(.25f,.66f,a,a+.056f,.025f,iron);
            }
            Count++;
        }
        if(Count==0)return;
        geometry=new Mesh{name="Cast iron tree grates",indexFormat=positions.Count>65535?IndexFormat.UInt32:IndexFormat.UInt16};
        geometry.SetVertices(positions);geometry.SetNormals(normals);geometry.SetColors(colors);geometry.SetTriangles(indices,0);
        gameObject.AddComponent<MeshFilter>().sharedMesh=geometry;
        var draw=gameObject.AddComponent<MeshRenderer>();draw.sharedMaterial=street;draw.shadowCastingMode=ShadowCastingMode.Off;
    }
    void OnDestroy(){if(geometry)Destroy(geometry);}
}