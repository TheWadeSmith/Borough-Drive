using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

static class StreetTrees
{
    // Each geographic crown has three seven-sided rings of quads and a seven-point top.
    const int CrownPoints=91;
    public static Mesh Canopies(string name,Vector3[] source,bool distant=false,bool detailedNeedles=false){
        if(source.Length%CrownPoints!=0)throw new System.IO.InvalidDataException("Unexpected tree crown in "+name);
        var crowns=new Bounds[source.Length/CrownPoints];
        for(int b=0;b<source.Length;b+=CrownPoints){
            var bounds=new Bounds(source[b],Vector3.zero);for(int j=1;j<CrownPoints;j++)bounds.Encapsulate(source[b+j]);
            crowns[b/CrownPoints]=bounds;
        }
        return Canopies(name,crowns,distant,detailedNeedles);
    }
    public static Mesh Canopies(string name,IReadOnlyList<Bounds> crowns,bool distant,bool detailedNeedles=false){
        var verts=new List<Vector3>();var uv=new List<Vector2>();var norm=new List<Vector3>();var colors=new List<Color32>();var indices=new List<int>();
        bool pine=name.Contains("conifer"),shrub=name.StartsWith("Shrub");
        bool regionalPine=pine&&name.Contains(" regional");
        foreach(var bounds in crowns){
            bool denseNeedles=regionalPine && detailedNeedles && !distant;
            var center=bounds.center;float radius=(bounds.extents.x+bounds.extents.z)*.5f;
            var random=new System.Random(Mathf.RoundToInt(center.x*151+center.z*327));
            float Rand()=> (float)random.NextDouble();
            bool fine=name.Contains(" fine [");
            if(distant && !pine && !shrub){
                DistantBroadleaf(bounds,fine,random,verts,uv,norm,colors,indices);
                continue;
            }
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
                    if(denseNeedles){
                        // Keep the baseline inner crown and seat the detailed
                        // branchlets over it without reusing the broad outer cards.
                        start=center+lean*t-radial*(branch*.24f)+Vector3.up*bounds.extents.y*(-.91f+1.45f*t);
                        tip=start+radial*(branch*1.22f)+Vector3.up*bounds.extents.y*(.38f+.23f*t);
                        float wingTilt=(n%2==0?1:-1)*(11+(n*7)%17);
                        across=Quaternion.AngleAxis(wingTilt,radial)*across*1.08f;
                    }else if(regionalPine){
                        // Stagger the twig fans within each primary tier.
                        bool fork=n%3==1;
                        float station=2*Rand()-1;
                        var turn=Quaternion.AngleAxis(station*(fork?26:13),Vector3.up);
                        radial=turn*radial;
                        across=Quaternion.AngleAxis(station*(fork?38:24),radial)*(turn*across)*(fork?.75f:1.02f);
                        float shelf=-.91f+1.49f*t+station*(.06f+.035f*(1-t));
                        start=center+lean*t-radial*(branch*(fork?-.10f:.18f))+Vector3.up*bounds.extents.y*shelf;
                        var limb=radial*(branch*(fork?.87f:1.18f));
                        tip=start+limb+Vector3.up*bounds.extents.y*(.29f+.28f*t+station*.17f);
                        if(t>.80f && !fork)
                            tip+=Vector3.up*bounds.extents.y*.12f;
                    }
                    int k=verts.Count;
                    float u=pine?.502f:.002f,v=u+.496f;
                    if(denseNeedles && (ring+n)%2==0){u-=.5f;v-=.5f;}
                    if(n%2==0)(u,v)=(v,u);
                    var normal=(radial+Vector3.up*(.32f+t)).normalized;
                    var tint=treeTint*Mathf.Lerp(.79f,1.05f,t*.65f+Rand()*.35f);
                    if(denseNeedles)tint=Color.Lerp(tint,new Color(.88f,.91f,.82f),.26f);
                    void Section(Vector3 mid,Vector3 wing,float along,Vector3 light){
                        float row=denseNeedles?.005f+along*.49f:along;
                        verts.Add(mid-wing);verts.Add(mid+wing);uv.Add(new Vector2(u,row));uv.Add(new Vector2(v,row));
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
            if(denseNeedles && crowns.Count<=16)
                NearConifer(bounds,verts,uv,norm,colors,indices);
            if(!pine && !shrub && !distant && crowns.Count<=16)
                Broadleaf(bounds,fine,verts,uv,norm,colors,indices);
        }
        var mesh=new Mesh{name=name,indexFormat=verts.Count>65535?IndexFormat.UInt32:IndexFormat.UInt16};
        mesh.SetVertices(verts);mesh.SetNormals(norm);mesh.SetUVs(0,uv);mesh.SetColors(colors);mesh.SetTriangles(indices,0);mesh.RecalculateBounds();return mesh;
    }

    static void DistantBroadleaf(Bounds bounds,bool fine,System.Random random,List<Vector3> verts,List<Vector2> uv,
                                 List<Vector3> norm,List<Color32> colors,List<int> indices)
    {
        var center=bounds.center;
        var extent=bounds.extents;
        float Rand()=> (float)random.NextDouble();
        float phase=Rand()*2*Mathf.PI;
        var tint=Color.Lerp(new Color(.64f,.76f,.55f),new Color(.97f,1,.81f),Rand());

        Vector3 At(Vector3 offset,float height){
            float horizontal=Mathf.Max(1,Mathf.Sqrt(offset.x*offset.x+offset.z*offset.z));
            return center+new Vector3(extent.x*offset.x/horizontal,
                                      extent.y*(2*Mathf.Clamp(height,0,1)-1),
                                      extent.z*offset.z/horizontal);
        }

        // Spend the existing ten quads across the height of the crown.
        // Adjacent sprays turn and tilt independently, overlapping in projection
        // without leaving the gap across the middle of two flat whorls.
        for(int spray=0;spray<10;spray++){
            float tier=(spray*3%10)/9f;
            float height=.22f+.56f*tier+(Rand()-.5f)*.08f;
            float heading=phase+spray*2.399963f+(Rand()-.5f)*.26f;
            var radial=new Vector3(Mathf.Cos(heading),0,Mathf.Sin(heading));
            float fullness=Mathf.Sin(Mathf.PI*tier);
            float reach=.14f+.29f*fullness+.08f*Rand();
            float width=(.54f+.25f*fullness)*(.89f+.22f*Rand());
            float tilt=(Rand()-.5f)*.23f;
            var wing=Vector3.Cross(Vector3.up,radial)*width;
            var bottom=radial*(reach*.60f);
            var top=radial*(reach+.16f);
            float span=.19f+.07f*Rand();
            int k=verts.Count;
            verts.Add(At(bottom-wing*.72f,height-span-tilt));
            verts.Add(At(bottom+wing*.72f,height-span+tilt));
            verts.Add(At(top-wing,height+span-tilt));
            verts.Add(At(top+wing,height+span+tilt));
            float u0=.002f,u1=.498f;
            if(spray%2==0)(u0,u1)=(u1,u0);
            uv.Add(new Vector2(u0,.10f));uv.Add(new Vector2(u1,.10f));
            uv.Add(new Vector2(u0,fine?.93f:.87f));uv.Add(new Vector2(u1,fine?.93f:.87f));
            var normal=(radial+Vector3.up*.88f).normalized;
            var shade=tint*Mathf.Lerp(.78f,1.03f,tier*.65f+Rand()*.35f);
            for(int i=0;i<4;i++){
                norm.Add(normal);colors.Add(shade);
            }
            indices.Add(k);indices.Add(k+1);indices.Add(k+3);
            indices.Add(k);indices.Add(k+3);indices.Add(k+2);
        }
    }

    static void Broadleaf(Bounds bounds,bool fine,List<Vector3> verts,List<Vector2> uv,
                          List<Vector3> norm,List<Color32> colors,List<int> indices)
    {
        var center=bounds.center;
        var extent=bounds.extents;
        float radius=(extent.x+extent.z)*.5f;
        var random=new System.Random(Mathf.RoundToInt(center.x*151+center.z*327));
        float Rand()=> (float)random.NextDouble();
        float phase=Rand()*2*Mathf.PI;
        var lean=new Vector2((Rand()-.5f)*.27f,(Rand()-.5f)*.27f);
        var treeTint=Color.Lerp(new Color(.65f,.74f,.53f),new Color(.95f,1,.77f),Rand());
        Vector3 Point(float x,float y,float z) =>
            center+new Vector3(x*extent.x,(2*y-1)*extent.y,z*extent.z);
        Vector3 Bounded(Vector3 point){
            // Keep the authored envelope independent of slope and preserve room
            // below a street crown. Hard corners of the bounding box stay empty.
            var offset=point-center;
            float x=offset.x/Mathf.Max(.001f,extent.x), z=offset.z/Mathf.Max(.001f,extent.z);
            float taper=Mathf.Max(1,Mathf.Sqrt(x*x+z*z));
            return center+new Vector3(offset.x/taper,Mathf.Clamp(offset.y,-extent.y,extent.y),offset.z/taper);
        }
        for(int limb=0;limb<10;limb++){
            // Eight staggered lateral limbs and two narrower leaders share a
            // branching silhouette at both LODs. There is no horizontal ring.
            bool leader=limb>=8;
            float height=leader ? .64f+(limb-8)*.11f : .12f+((limb*3)%8)*.065f;
            height+=(Rand()-.5f)*.10f;
            float angle=phase+limb*2.399963f+(Rand()-.5f)*.46f;
            float reach=leader ? .40f-(limb-8)*.09f : .70f+.25f*Rand();
            if(!leader && height<.25f)reach*=.85f;
            float rise=leader ? .20f : .16f+.15f*Rand();
            const int sprays=1;
            for(int spray=0;spray<sprays;spray++){
                // Reserve some air between lobes. Each fork uses the same
                // primary direction but fans onto its own tinted leaf plane.
                bool main=spray==0;
                float turn=main ? 0 : (spray%2==0?-1:1)*(.28f+.38f*Rand());
                float heading=angle+turn;
                var radial=new Vector3(Mathf.Cos(heading),0,Mathf.Sin(heading));
                var across=Vector3.Cross(Vector3.up,radial);
                float root=main ? .06f+.09f*Rand() : .19f+.28f*Rand();
                float tip=reach*(main ? 1 : .70f+.25f*Rand());
                if(spray==2){
                    root*=.27f;
                    tip*=.68f;
                }
                float pocket=(Rand()-.5f)*.11f;
                float rootH=height+pocket;
                float tipH=rootH+rise*(main?1:.64f+.35f*Rand());
                var start=Point(lean.x*rootH+radial.x*root,rootH,lean.y*rootH+radial.z*root);
                var end=Point(lean.x*tipH+radial.x*tip,tipH,lean.y*tipH+radial.z*tip);
                float breadth=radius*(main ? .30f+.15f*Rand() : .18f+.16f*Rand())*(leader?.79f:1);
                float bend=(Rand()-.5f)*.43f;
                var wing=across*breadth+Vector3.up*(bend*breadth);
                var tipWing=(across+Vector3.up*(bend+.23f))*breadth*(.55f+.15f*Rand());
                float middleAt=.44f+.19f*Rand();
                var middle=Vector3.Lerp(start,end,middleAt)+Vector3.up*(radius*(.045f+.075f*Rand()));
                var normal=(radial*.66f+Vector3.up*(.76f+.20f*Rand())).normalized;
                var shade=treeTint*Mathf.Lerp(.76f,1.06f,.42f*Rand()+.57f*height);
                bool reverse=Rand()<.5f;
                float left=reverse?.498f:.002f, right=reverse?.002f:.498f;
                int first=verts.Count;
                void Section(Vector3 point,Vector3 width,float along,Vector3 light){
                    verts.Add(Bounded(point-width));verts.Add(Bounded(point+width));
                    uv.Add(new Vector2(left,along));uv.Add(new Vector2(right,along));
                    norm.Add(light);norm.Add(light);colors.Add(shade);colors.Add(shade);
                }
                Section(start,wing*.41f,0,normal);
                Section(middle,wing,middleAt,(normal+Vector3.up*.24f).normalized);
                Section(end,tipWing,fine?.96f:1,normal);
                for(int pair=first;pair<verts.Count-2;pair+=2){
                    indices.Add(pair);indices.Add(pair+1);indices.Add(pair+3);
                    indices.Add(pair);indices.Add(pair+3);indices.Add(pair+2);
                }
            }
        }
    }

    static void NearConifer(Bounds bounds,List<Vector3> verts,List<Vector2> uv,List<Vector3> norm,
                            List<Color32> colors,List<int> indices)
    {
        var center=bounds.center;var extent=bounds.extents;
        var random=new System.Random(Mathf.RoundToInt(center.x*151+center.z*327));
        float Rand()=> (float)random.NextDouble();
        float phase=Rand()*2*Mathf.PI;
        Vector3 At(Vector3 ray,float reach,float high)=>center+
            new Vector3(ray.x*extent.x*reach,extent.y*(2*Mathf.Clamp(high,0,1)-1),ray.z*extent.z*reach);
        // Stagger the limb anchors. Their smaller secondaries share a woody
        // attachment but tilt at different angles, leaving irregular gaps.
        for(int limb=0;limb<8;limb++){
            float high=.10f+limb*.104f+(Rand()-.5f)*.061f;
            float angle=phase+limb*2.399963f+(Rand()-.5f)*.51f;
            float reach=(1.08f-.78f*high)*(.77f+.27f*Rand());
            var parent=new Vector3(Mathf.Cos(angle),0,Mathf.Sin(angle));
            var anchor=At(parent,.04f,high);
            var elbow=At(parent,reach*.46f,high+.047f);
            for(int fork=0;fork<2;fork++){
                float direction=fork==0?0:(fork==1?-1:1)*(.39f+.36f*Rand());
                var heading=new Vector3(Mathf.Cos(angle+direction),0,Mathf.Sin(angle+direction));
                float inner=fork==0?.42f:fork==1?.20f:.05f;
                float full=fork==0?1:fork==1?.86f:.64f;
                var start=Vector3.Lerp(anchor,elbow,inner);
                var end=At(heading,reach*full,high+(fork==2?.157f:.085f)+.052f*Rand());
                float span=Vector3.Distance(start,end);
                var across=Vector3.Cross(Vector3.up,heading)*span*(.44f+.18f*Rand());
                across=Quaternion.AngleAxis((Rand()-.5f)*103,heading)*across;
                var normal=(heading*.57f+Vector3.up*(.69f+.29f*Rand())).normalized;
                var tint=Color.Lerp(new Color(.72f,.77f,.69f),new Color(.97f,1,.87f),Rand());
                int tile=random.Next(2);
                float left=tile*.5f+.004f,right=left+.492f;
                const float bottom=.505f;
                if(Rand()<.5f)(left,right)=(right,left);
                int first=verts.Count;
                void Section(Vector3 point,Vector3 width,float along,Vector3 light){
                    verts.Add(point-width);verts.Add(point+width);
                    uv.Add(new Vector2(left,bottom+along*.49f));uv.Add(new Vector2(right,bottom+along*.49f));
                    norm.Add(light);norm.Add(light);colors.Add(tint);colors.Add(tint);
                }
                Section(start,across*.63f,0,normal);
                Section(Vector3.Lerp(start,end,.53f)+Vector3.up*(span*.10f),across,.53f,
                        (normal+Vector3.up*.25f).normalized);
                Section(end,across*.64f,1,normal);
                for(int i=first;i<first+4;i+=2){
                    indices.Add(i);indices.Add(i+1);indices.Add(i+3);
                    indices.Add(i);indices.Add(i+3);indices.Add(i+2);
                }
            }
        }
    }

}

