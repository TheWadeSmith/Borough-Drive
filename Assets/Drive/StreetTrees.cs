using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

static class StreetTrees
{
    // Each geographic crown has three seven-sided rings of quads and a seven-point top.
    const int CrownPoints=91;
    public static Mesh Canopies(string name,Vector3[] source,bool distant=false){
        if(source.Length%CrownPoints!=0)throw new System.IO.InvalidDataException("Unexpected tree crown in "+name);
        var crowns=new Bounds[source.Length/CrownPoints];
        for(int b=0;b<source.Length;b+=CrownPoints){
            var bounds=new Bounds(source[b],Vector3.zero);for(int j=1;j<CrownPoints;j++)bounds.Encapsulate(source[b+j]);
            crowns[b/CrownPoints]=bounds;
        }
        return Canopies(name,crowns,distant);
    }
    public static Mesh Canopies(string name,IReadOnlyList<Bounds> crowns,bool distant){
        var verts=new List<Vector3>();var uv=new List<Vector2>();var norm=new List<Vector3>();var colors=new List<Color32>();var indices=new List<int>();
        bool pine=name.Contains("conifer"),shrub=name.StartsWith("Shrub");
        bool regionalPine=pine&&name.Contains(" regional");
        foreach(var bounds in crowns){
            var center=bounds.center;float radius=(bounds.extents.x+bounds.extents.z)*.5f;
            var random=new System.Random(Mathf.RoundToInt(center.x*151+center.z*327));
            float Rand()=> (float)random.NextDouble();
            bool fine=name.Contains(" fine [");
            var lean=new Vector3(Rand()-.5f,0,Rand()-.5f)*radius*.45f;
            var treeTint=Color.Lerp(new Color(.64f,.76f,.55f),new Color(.97f,1,.81f),Rand());
            int rings=regionalPine?(distant?5:6):distant?(pine?3:2):shrub?2:pine?5:4;
            for(int ring=0;ring<rings;ring++){
                float t=ring/(float)(rings-1);
                int count=regionalPine?(distant?6:8):distant?5:shrub?7:pine?9:ring==3?5:9;float phase=Rand()*Mathf.PI*2;
                for(int n=0;n<count;n++){
                    float ang=phase+2*Mathf.PI*n/count;var radial=new Vector3(Mathf.Cos(ang),0,Mathf.Sin(ang));
                    float reach=regionalPine?1.02f-.78f*t:pine?1.10f-.99f*t:.78f+.28f*Mathf.Sin(Mathf.PI*t)-.22f*t;
                    float branch=radius*reach*(.82f+.34f*Rand())*(fine&&!pine?1.13f:1);
                    var across=Vector3.Cross(Vector3.up,radial)*branch*((distant?.89f:pine?.59f:.62f)+Rand()*.19f);
                    var start=center+lean*t+radial*(branch*.13f)+Vector3.up*(bounds.extents.y*(-.95f+t*(pine?1.94f:1.32f)+.09f*Rand()));
                    var tip=start+radial*branch+Vector3.up*bounds.extents.y*(pine?-.16f*(1-t)+.12f*t:.32f+.65f*Rand());
                    if(regionalPine){
                        // Let neighboring tiers overlap vertically. Start sprays across
                        // the trunk so the upper taper reads as one connected crown.
                        start=center+lean*t-radial*(branch*.24f)+Vector3.up*(bounds.extents.y*(-.91f+1.45f*t));
                        tip=start+radial*(branch*1.22f)+Vector3.up*bounds.extents.y*(.38f+.23f*t);
                        across*=1.12f;
                    }
                    int k=verts.Count;
                    float u=pine?.502f:.002f,v=u+.496f;
                    if(n%2==0)(u,v)=(v,u);
                    var normal=(radial+Vector3.up*(.32f+t)).normalized;
                    var tint=treeTint*Mathf.Lerp(.79f,1.05f,t*.65f+Rand()*.35f);
                    void Section(Vector3 mid,Vector3 wing,float along,Vector3 light){
                        verts.Add(mid-wing);verts.Add(mid+wing);uv.Add(new Vector2(u,along));uv.Add(new Vector2(v,along));
                        norm.Add(light);norm.Add(light);colors.Add(tint);colors.Add(tint);
                    }
                    float lowerUv=regionalPine?.16f:0;
                    float upperUv=regionalPine&&fine?.72f:1;
                    Section(start,across*.63f,lowerUv,normal);
                    if(!distant){
                        var arch=Vector3.Lerp(start,tip,.54f)+Vector3.up*(branch*(pine?.12f:.22f));
                        Section(arch,across,Mathf.Lerp(lowerUv,upperUv,.54f),(normal+Vector3.up*.4f).normalized);
                    }
                    var twist=Quaternion.AngleAxis((Rand()-.5f)*48,radial);
                    Section(tip,twist*across*.90f,upperUv,normal);
                    for(int pair=k;pair<verts.Count-2;pair+=2){
                        indices.Add(pair);indices.Add(pair+1);indices.Add(pair+3);
                        indices.Add(pair);indices.Add(pair+3);indices.Add(pair+2);
                    }
                }
            }
        }
        var mesh=new Mesh{name=name,indexFormat=verts.Count>65535?IndexFormat.UInt32:IndexFormat.UInt16};
        mesh.SetVertices(verts);mesh.SetNormals(norm);mesh.SetUVs(0,uv);mesh.SetColors(colors);mesh.SetTriangles(indices,0);mesh.RecalculateBounds();return mesh;
    }
}

