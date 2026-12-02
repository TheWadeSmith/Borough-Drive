using System;
using System.Collections.Generic;
using UnityEngine;

// District meshes have identity transforms and store their vertices in map coordinates.
public sealed class FurnitureTile : MonoBehaviour
{
    internal DistrictFurniture district;
    internal int standalone=-1;
    internal int paneStart=-1;
    MeshFilter filter;
    MeshCollider solid;
    Mesh source,live,replacementBase;
    internal int[] triangles,owner;
    readonly List<int> kept=new();
    public Bounds Bounds=>GetComponent<Renderer>().bounds;

    internal void BindStreamed(DistrictFurniture furniture,int[] ids,Vector2Int[] spans)
    {
        district=furniture;
        filter=GetComponent<MeshFilter>();
        solid=GetComponent<MeshCollider>();
        source=filter.sharedMesh;
        triangles=source.triangles;
        owner=new int[triangles.Length/3];
        int offset=0;
        for(int i=0;i<spans.Length;i++)
        {
            var span=spans[i];
            if(span.x!=offset || span.y<=0 || span.y%3!=0 || (long)offset+span.y>triangles.Length)
                throw new System.IO.InvalidDataException("Invalid municipal guardrail span");
            Array.Fill(owner,ids[i],offset/3,span.y/3);
            offset+=span.y;
        }
        if(offset!=triangles.Length)throw new System.IO.InvalidDataException("Unowned municipal guardrail faces");
    }

    internal void Index(){
        if(owner!=null)return;
        filter=GetComponent<MeshFilter>();solid=GetComponent<MeshCollider>();source=filter.sharedMesh;
        triangles=source.triangles;
        owner=new int[triangles.Length/3];Array.Fill(owner,-1);
        if(paneStart>=0){
            for(int i=0;i<owner.Length;i++)owner[i]=paneStart+i/2;
            return;
        }
        var vertices=source.vertices;
        var map= district.Map.streetObjects;
        bool signs=name.StartsWith("CivicSigns"),body=name.StartsWith("Street furniture bodies");
        string tile=name.Substring(name.IndexOf('[')>=0?name.IndexOf('['):name.Length);
        if(!signs&&map!=null&&map.Length>0&&!string.IsNullOrEmpty(map[0].tile)){
            for(int id=0;id<map.Length;id++){
                var item=map[id];if(item.tile!=tile)continue;
                var span=body?item.body:item.detail;
                if(span!=null&&span.Length==2&&span[0]>=0&&span[1]>=0&&(long)span[0]+span[1]<=triangles.Length)
                    Array.Fill(owner,id,span[0]/3,span[1]/3);
            }
            return;
        }
        // Legacy map packs predate ownership ranges. Their furniture is batched by the
        // centre of the feature, including objects whose geometry crosses a tile edge.
        var candidates=district.Nearby(Bounds,tile,signs);
        for(int i=0;i<owner.Length;i++){
            int k=i*3;
            Vector3 centre=(vertices[triangles[k]]+vertices[triangles[k+1]]+vertices[triangles[k+2]])/3;
            if(signs&&i%2==1){owner[i]=owner[i-1];continue;}
            if(signs&&k+5<triangles.Length)centre=(vertices[triangles[k]]+vertices[triangles[k+2]])*.5f;
            owner[i]=district.Nearest(centre,candidates);
        }
    }
    internal void HideReplaced(HashSet<int> selected){
        Index();
        if(!Array.Exists(owner,selected.Contains))return;
        var indices=new List<int>(triangles.Length);
        var owners=new List<int>(owner.Length);
        for(int i=0;i<owner.Length;i++){
            if(selected.Contains(owner[i]))continue;
            indices.Add(triangles[i*3]);indices.Add(triangles[i*3+1]);indices.Add(triangles[i*3+2]);
            owners.Add(owner[i]);
        }
        triangles=indices.ToArray();owner=owners.ToArray();
        replacementBase=Instantiate(source);replacementBase.SetTriangles(triangles,0,false);
        source=replacementBase;filter.sharedMesh=source;
        if(solid)solid.sharedMesh=triangles.Length==0?null:source;
    }
    internal int Identify(Vector3 point,int triangle){
        if(standalone>=0)return standalone;
        Index();
        if(triangle>=0){
            if(live&&triangle<kept.Count/3)return owner[originalFaces[triangle]];
            if(!live&&triangle<owner.Length)return owner[triangle];
        }
        if(paneStart>=0)return -1;
        return district.Nearest(point,district.Nearby(Bounds,name.Substring(Math.Max(0,name.IndexOf('['))),false));
    }
    readonly List<int> originalFaces=new();
    internal void Remove(int id,FractureFragments fragments){
        Index();
        if(Array.IndexOf(owner,id)<0)return;
        if(!live){live=Instantiate(source);filter.sharedMesh=live;}
        kept.Clear();originalFaces.Clear();
        List<int> removed=fragments!=null?new List<int>():null;
        for(int i=0;i<owner.Length;i++){
            var pick=owner[i]==id&&removed!=null?removed:district.Hidden(owner[i])?null:kept;
            if(pick==null)continue;
            if(pick==kept)originalFaces.Add(i);
            int k=i*3;pick.Add(triangles[k]);pick.Add(triangles[k+1]);pick.Add(triangles[k+2]);
        }
        if(removed!=null)fragments.Add(source,removed,GetComponent<MeshRenderer>());
        live.SetTriangles(kept,0,false);
        if(solid){solid.sharedMesh=null;if(kept.Count>0)solid.sharedMesh=live;}
    }
    internal void Restore(){
        if(!live)return;
        filter.sharedMesh=source;if(solid)solid.sharedMesh=source;
        Destroy(live);live=null;
    }
    int TriangleOwner(int triangle){
        Index();
        if(triangle<0||triangle>=owner.Length)return -1;
        return live?(triangle<originalFaces.Count?owner[originalFaces[triangle]]:-1):owner[triangle];
    }

    // Query exact triangle owners before a single mesh or collider is changed.
    int ContactOwner(ContactPoint contact){
        if(!(contact.thisCollider is MeshCollider tile))return -1;
        Vector3 point=contact.point,normal=contact.normal;
        for(int side=1;side>=-1;side-=2){
            var ray=new Ray(point+normal*(.12f*side),normal*-side);
            if(tile.Raycast(ray,out var face,.24f)&&Mathf.Abs(face.distance-.12f)<.075f)
                return TriangleOwner(face.triangleIndex);
        }
        return -1;
    }

    bool FenceImpact(Collision collision,DriveCar car){
        if(standalone>=0||!name.StartsWith("Street furniture bodies",System.StringComparison.Ordinal))return false;
        Vector3 incoming=Vector3.ProjectOnPlane(car.ApproachVelocity,Vector3.up);
        float speed=incoming.magnitude;
        if(speed<DistrictFurniture.FenceThreshold)return false;
        var panels=new SortedSet<int>();
        var forward=incoming/speed;
        float closing=0;
        bool blocked=false;
        for(int i=0;i<collision.contactCount;i++){
            var contact=collision.GetContact(i);
            var normal=Vector3.ProjectOnPlane(contact.normal,Vector3.up).normalized;
            float approach=Mathf.Abs(Vector3.Dot(incoming,normal));
            if(approach<DistrictFurniture.FenceThreshold)continue;
            int id=ContactOwner(contact);
            if(id<0)continue;
            if(!district.IsFence(id)){blocked=true;continue;}
            if(district.Hidden(id))continue;
            panels.Add(id);
            closing=Mathf.Max(closing,approach);
        }
        if(panels.Count==0)return false;

        // CCD and the first collider pair can report only the earliest span.
        // Sweep the actual leading chassis faces through one physics step so the
        // rest of the bumper can collect a neighbouring span in the same hit.
        var hits=new RaycastHit[12];
        float reach=.18f+Mathf.Min(.52f,speed*Time.fixedDeltaTime);
        foreach(var box in car.GetComponents<BoxCollider>()){
            if(!box.enabled||box.isTrigger)continue;
            Vector3 localForward=box.transform.InverseTransformDirection(forward);
            var half=box.size*.5f;
            for(int axis=0;axis<=2;axis+=2){
                if(Mathf.Abs(localForward[axis])<.15f)continue;
                int other=2-axis;
                int columns=Mathf.Max(1,Mathf.CeilToInt(box.size[other]/.075f));
                for(int j=0;j<=columns;j++)for(int y=0;y<3;y++){
                    var point=box.center;
                    point[axis]+=Mathf.Sign(localForward[axis])*(half[axis]-.025f);
                    point[other]+=Mathf.Lerp(-half[other]+.002f,half[other]-.002f,(float)j/columns);
                    point.y+=half.y*(y-1)*.96f;
                    int count=Physics.RaycastNonAlloc(box.transform.TransformPoint(point),forward,hits,reach,
                                                     1|(1<<11),QueryTriggerInteraction.Ignore);
                    if(count==hits.Length){blocked=true;continue;}
                    int closest=-1;
                    for(int k=0;k<count;k++)
                        if(hits[k].rigidbody!=car.Body&&(closest<0||hits[k].distance<hits[closest].distance))closest=k;
                    if(closest<0)continue;
                    var hit=hits[closest];
                    var tile=hit.collider.GetComponent<FurnitureTile>();
                    int id=tile&&tile.district==district?tile.TriangleOwner(hit.triangleIndex):-1;
                    if(!district.IsFence(id)){blocked=true;continue;}
                    if(!district.Hidden(id))panels.Add(id);
                }
            }
        }
        district.HitFences(panels,collision,car,forward,speed,closing,blocked);
        return true;
    }

    void OnCollisionEnter(Collision collision){
        if(!district||!collision.rigidbody||collision.contactCount==0)return;
        var rb=collision.rigidbody;
        var car=rb.GetComponent<DriveCar>();
        if(!car&&!(rb.gameObject.layer==11&&rb.GetComponent<VehicleWear>()))return;
        if(car&&FenceImpact(collision,car))return;
        Vector3 impact=car?car.ApproachVelocity:collision.relativeVelocity;
        var hit=collision.GetContact(0);
        int face=-1;
        if(standalone<0&&hit.thisCollider is MeshCollider tileCollider){
            Vector3 start=hit.point-hit.normal*.25f;
            if(tileCollider.Raycast(new Ray(start,hit.normal),out var surface,.5f))face=surface.triangleIndex;
        }
        var id=Identify(hit.point,face);
        if(district.IsFence(id)){
            // Driver fences use the exact-contact path above. Never fracture a
            // span solely from the batched tile's nearest-origin fallback.
            if(!car&&ContactOwner(hit)==id){
                var fenceNormal=Vector3.ProjectOnPlane(hit.normal,Vector3.up).normalized;
                district.Crash(id,fenceNormal*Mathf.Abs(Vector3.Dot(fenceNormal,impact)));
            }
            return;
        }
        var mount=car?GetComponent<SignMount>():null;
        if(!mount){district.Crash(id,impact);return;}
        float closing=BreakawayPole.Closing(collision,car,out var normal);
        if(closing<mount.Threshold)return;
        district.Shear(id,normal*closing);
        BreakawayPole.Release(rb,normal,mount.ResidualSpeed(closing,rb.mass));
    }
    void OnDestroy(){if(live)Destroy(live);if(replacementBase)Destroy(replacementBase);}
}
