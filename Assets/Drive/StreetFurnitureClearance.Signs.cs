using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;


public sealed partial class StreetFurnitureClearance
{
    const float WalkHeadroom=2.1f;
    const float WalkWidth=1.25f;
    const float MaxSignMove=4f;
    readonly RaycastHit[] groundHits=new RaycastHit[24];
    readonly Collider[] obstacles=new Collider[48];

    static List<Vector2> Shift(List<Vector2> shape,Vector2 offset){
        return shape.ConvertAll(p=>p+offset);
    }
    static float MastRadius(BreakawayPole pole){
        var shaft=pole.GetComponent<CapsuleCollider>();
        var mesh=pole.GetComponent<MeshFilter>();
        if(!shaft||!mesh||!mesh.sharedMesh||!mesh.sharedMesh.isReadable)return float.PositiveInfinity;
        var at=XY(pole.Base);
        float radius=(XY(shaft.transform.TransformPoint(shaft.center))-at).magnitude+
                     shaft.radius*Mathf.Max(Mathf.Abs(shaft.transform.lossyScale.x),Mathf.Abs(shaft.transform.lossyScale.z));
        foreach(var v in mesh.sharedMesh.vertices)
            radius=Mathf.Max(radius,(XY(mesh.transform.TransformPoint(v))-at).magnitude);
        return radius;
    }
    static bool CrossingClear(float x,float z,float radius,float cx,float cz,float dx,float dz,float reach){
        double length=Math.Sqrt(dx*dx+dz*dz);
        if(length<.0001)return true;
        double ux=dx/length,uz=dz/length;
        reach=Math.Min(22,Math.Max(2,reach));
        double along=Math.Min(reach,Math.Max(-reach,(x-cx)*ux+(z-cz)*uz));
        double ex=x-cx-along*ux,ez=z-cz-along*uz;
        double limit=1.30+radius+.001;
        return ex*ex+ez*ez>limit*limit;
    }
    bool WalkFloor(Vector2 p,out float y){
        y=float.NegativeInfinity;
        float terrain=ground.Height(p.x,p.y);
        int count=Physics.RaycastNonAlloc(new Vector3(p.x,terrain+1.5f,p.y),Vector3.down,groundHits,2.5f,1,QueryTriggerInteraction.Ignore);
        if(count==groundHits.Length)return false;
        for(int i=0;i<count;i++){
            var hit=groundHits[i];
            string n=hit.collider.name;
            if(hit.normal.y<.96f||!hit.collider.transform.IsChildOf(geometry.transform))continue;
            if(n.StartsWith("Sidewalks")||n.StartsWith("Mapped paving")||n.StartsWith("Walkways")||n.StartsWith("Surveyed paths"))
                y=Mathf.Max(y,hit.point.y);
        }
        return !float.IsNegativeInfinity(y);
    }
    bool ClearBox(BreakawayPole own,Vector3 center,Vector3 half,Quaternion rotation,bool walking=false){
        int count=Physics.OverlapBoxNonAlloc(center,half,obstacles,rotation,~0,QueryTriggerInteraction.Ignore);
        if(count==obstacles.Length)return false;
        for(int i=0;i<count;i++){
            var hit=obstacles[i];
            if(own&&hit.transform.IsChildOf(own.transform))continue;
            if(walking&&hit.transform.IsChildOf(geometry.transform)&&
               (hit.name.StartsWith("Sidewalks")||hit.name.StartsWith("Mapped paving")||hit.name.StartsWith("Surveyed paths")||hit.name.StartsWith("Walkways")))continue;
            // Moving actors cannot determine the layout on a peer or a later visit.
            if(hit.attachedRigidbody&&!hit.GetComponentInParent<BreakawayPole>())continue;
            if(hit.transform.IsChildOf(geometry.transform.parent))return false;
        }
        return true;
    }
    static List<Vector2> Rectangle(Vector2 center,Vector2 along,float halfLength,float halfWidth){
        var side=new Vector2(-along.y,along.x)*halfWidth;
        var end=along*halfLength;
        return new List<Vector2>{center-end-side,center+end-side,center+end+side,center-end+side};
    }
    bool Bypass(BreakawayPole pole,Vector2 post,Vector2 along,out List<Vector2> strip){
        // Connect both sides past the shaft. Check floor coverage and the entire
        // wheelchair-width swept volume, including static furnishings and walls.
        var side=new Vector2(-along.y,along.x);
        var center=post+side*(.21f+WalkWidth*.5f);
        strip=Rectangle(center,along,1.0f,WalkWidth*.5f);
        if(Intersects(strip,true))return false;
        float lo=float.PositiveInfinity,hi=float.NegativeInfinity;
        for(int i=0;i<=6;i++)for(int j=0;j<=4;j++){
            var p=center+along*(i/3f-1)+side*(WalkWidth*(j/4f-.5f));
            if(!WalkFloor(p,out var y))return false;
            lo=Mathf.Min(lo,y);hi=Mathf.Max(hi,y);
        }
        if(hi-lo>.15f)return false;
        var facing=Quaternion.LookRotation(new Vector3(along.x,0,along.y));
        return ClearBox(pole,new Vector3(center.x,(hi+lo+WalkHeadroom)*.5f+.015f,center.y),
                        new Vector3(WalkWidth*.5f,(WalkHeadroom+hi-lo)*.5f-.015f,1),facing,true);
    }
    sealed class SignBlade {
        public BoxCollider box;
        public List<Vector2> outline;
        public Vector3 center,half;
        public float bottom;
    }
    bool SignCandidate(BreakawayPole pole,List<Vector2> baseHull,SignBlade[] blades,Vector2 offset,out float rise,out float clearance,out List<Vector2> route){
        rise=0;clearance=float.PositiveInfinity;route=null;
        var mast=Shift(baseHull,offset);var origin=XY(pole.Base);var post=origin+offset;
        if(Intersects(mast)||!WalkFloor(post,out var floor))return false;
        if(offset!=Vector2.zero){
            // Consecutive pavement and a swept mast wholly outside traffic keep
            // the sign on its original corner, including on divided streets.
            var swept=new List<Vector2>(baseHull);swept.AddRange(mast);
            if(Intersects(Hull(swept),true))return false;
            int steps=Mathf.CeilToInt(offset.magnitude/.22f);
            for(int i=0;i<=steps;i++)if(!WalkFloor(origin+offset*((float)i/steps),out _))return false;
            foreach(var corner in mast)if(!WalkFloor(corner,out _))return false;
            rise=floor-pole.Base.y;
            if(!ClearBox(pole,new Vector3(post.x,floor+2.02f,post.y),new Vector3(.12f,1.91f,.12f),Quaternion.identity))return false;
        }
        foreach(var blade in blades){
            var shape=Shift(blade.outline,offset);
            if(Intersects(shape,true))return false;
            var center=blade.center+new Vector3(offset.x,rise,offset.y);
            // Check both ends and the centre of the mounted face above the walking surface.
            float topFloor=floor;
            foreach(var p in shape)topFloor=Mathf.Max(topFloor,WalkFloor(p,out var y)?y:ground.Height(p.x,p.y)+.15f);
            if(WalkFloor(XY(center),out var midFloor))topFloor=Mathf.Max(topFloor,midFloor);
            clearance=Mathf.Min(clearance,blade.bottom+rise-topFloor);
            if(clearance<WalkHeadroom||!ClearBox(pole,center,blade.half,blade.box.transform.rotation))return false;
        }
        // The two signed street directions yield four possible sidewalk through routes.
        foreach(var blade in blades){
            var axis=XY(blade.box.transform.right).normalized;
            if(Bypass(pole,post,axis,out route)||Bypass(pole,post,-axis,out route))return true;
        }
        return false;
    }
    // Verges and yards off the pavement. The district's base road bed shows as asphalt wherever
    // nothing covers it, so it counts as road even outside the mapped carriageway.
    bool OpenGround(Vector2 p,out float y){
        y=float.NegativeInfinity;bool paved=false;
        float terrain=ground.Height(p.x,p.y);
        int count=Physics.RaycastNonAlloc(new Vector3(p.x,terrain+1.5f,p.y),Vector3.down,groundHits,2.5f,1,QueryTriggerInteraction.Ignore);
        if(count==groundHits.Length)return false;
        for(int i=0;i<count;i++){
            var hit=groundHits[i];
            if(hit.normal.y<.9f||!hit.collider.transform.IsChildOf(geometry.transform)||hit.point.y<=y)continue;
            y=hit.point.y;string n=hit.collider.name;
            paved=n.StartsWith("Road bed")||n.StartsWith("Paved lots")||n.StartsWith("Service aprons")||n.StartsWith("Parking");
        }
        return !paved&&!float.IsNegativeInfinity(y);
    }
    // Regulatory posts added at load follow the street-name post rules: off traffic and crossings,
    // clear of walls and fixtures, and beside a continuous walk when they stand on one.
    // 'plate' is local to the post's foot. 'roadPoint' is the centreline it serves.
    public static bool PostFits(StreetFixtures fixtures,Vector2 post,Vector2 roadPoint,Vector2 along,Bounds plate,Quaternion facing,out float floor){
        floor=0;
        return fixtureGuards.TryGetValue(fixtures,out var guard)&&guard.PostClear(post,roadPoint,along,plate,facing,out floor);
    }
    bool PostClear(Vector2 post,Vector2 roadPoint,Vector2 along,Bounds plate,Quaternion facing,out float floor){
        floor=0;
        const float shaft=.1f;
        if(Intersects(Rectangle(post,along,shaft,shaft)))return false;
        var outline=new List<Vector2>();
        for(int i=0;i<4;i++){
            var corner=plate.center+new Vector3((i&1)==0?-plate.extents.x:plate.extents.x,0,(i&2)==0?-plate.extents.z:plate.extents.z);
            outline.Add(post+XY(facing*corner));
        }
        outline=Hull(outline);
        if(Intersects(outline,true))return false;
        if(crossings!=null)foreach(var c in crossings){
            if(c==null||!float.IsFinite(c.dx+c.dz+c.x+c.z+c.reach))continue;
            if(!CrossingClear(post.x,post.y,shaft,c.x,c.z,c.dx,c.dz,c.reach))return false;
        }
        bool walking=WalkFloor(post,out floor);
        if(!walking&&!OpenGround(post,out floor))return false;
        // Headroom under both ends of the plate.
        foreach(var p in outline)if(WalkFloor(p,out var y)&&y>floor+plate.min.y-WalkHeadroom)return false;
        float top=plate.max.y;
        if(!ClearBox(null,new Vector3(post.x,floor+(top+.2f)*.5f,post.y),new Vector3(shaft,(top-.2f)*.5f,shaft),Quaternion.identity))return false;
        var centre=facing*plate.center;
        if(!ClearBox(null,new Vector3(post.x+centre.x,floor+centre.y,post.y+centre.z),plate.extents,facing))return false;
        // Nothing static between the carriageway and the post rejects sites inside or behind walls.
        var reach=post-roadPoint;
        if(!ClearBox(null,new Vector3((post.x+roadPoint.x)*.5f,floor+1.5f,(post.y+roadPoint.y)*.5f),new Vector3(.04f,.04f,reach.magnitude*.5f),
            Quaternion.LookRotation(new Vector3(reach.x,0,reach.y))))return false;
        return !walking||Bypass(null,post,along,out _)||Bypass(null,post,-along,out _);
    }
    bool RecoverSign(BreakawayPole pole){
        var basePoints=new List<Vector2>();
        var shaft=pole.GetComponent<CapsuleCollider>();
        var mesh=pole.GetComponent<MeshFilter>();
        if(!shaft||!mesh||!mesh.sharedMesh||!mesh.sharedMesh.isReadable)return false;
        Corners(basePoints,new Bounds(shaft.center,new Vector3(2*shaft.radius,shaft.height,2*shaft.radius)),shaft.transform);
        foreach(var v in mesh.sharedMesh.vertices)basePoints.Add(XY(mesh.transform.TransformPoint(v)));
        var mast=Hull(basePoints);
        var boxes=pole.GetComponentsInChildren<BoxCollider>();
        if(boxes.Length!=2)return false;
        var blades=Array.ConvertAll(boxes,box=>{
            var pts=new List<Vector2>();Corners(pts,new Bounds(box.center,box.size),box.transform);
            return new SignBlade{box=box,outline=Hull(pts),center=box.transform.TransformPoint(box.center),
                half=Vector3.Scale(box.size*.5f,box.transform.lossyScale),bottom=box.bounds.min.y};
        });
        var original=pole.Base;
        // Search in increasing distance with stable angular order relative to the first street.
        var along=XY(blades[0].box.transform.right).normalized;
        var across=new Vector2(-along.y,along.x);
        for(int ring=0;ring<=Mathf.RoundToInt(MaxSignMove/.4f);ring++){
            int count=ring==0?1:16;
            for(int i=0;i<count;i++){
                float a=i*(2*Mathf.PI/count);
                var offset=(along*Mathf.Cos(a)+across*Mathf.Sin(a))*(ring*.4f);
                if(!SignCandidate(pole,mast,blades,offset,out var rise,out var clearance,out var strip))continue;
                var to=original+new Vector3(offset.x,rise,offset.y);
                if(ring!=0){
                    pole.transform.position=to;pole.Body.position=to;pole.Base=to;
                    Physics.SyncTransforms();
                }
                if(Environment.GetEnvironmentVariable("BOROUGH_SIGN_AUDIT")=="1"){
                    var fmt=CultureInfo.InvariantCulture;
                    string Pt(Vector2 p)=>p.x.ToString("R",fmt)+","+p.y.ToString("R",fmt);
                    string Shape(List<Vector2> p)=>string.Join(" ",p.ConvertAll(Pt));
                    Debug.Log(string.Join("|","BD_SIGN",pole.index.ToString(),Pt(XY(original)),Pt(XY(pole.Base)),
                        clearance.ToString("R",fmt),Shape(Shift(mast,offset)),Shape(Shift(blades[0].outline,offset)),
                        Shape(Shift(blades[1].outline,offset)),Shape(strip)));
                }
                return true;
            }
        }
        return false;
    }
}
