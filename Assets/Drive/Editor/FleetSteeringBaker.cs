using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

public static class FleetSteeringBaker {
    static Vector3Int Key(Vector3 p)=>Vector3Int.RoundToInt(p*10000f);
    // Tag only connected steering-wheel faces. Dash and column vertices can share the wheel's bounds.
    public static void MarkWheels(){
        var fleet=AssetDatabase.LoadAssetAtPath<CityFleet>("Assets/Resources/Fleet/CityFleet.asset");
        for(int model=0;model<fleet.vehicles.Length;model++){
            var v=fleet.vehicles[model];var pos=v.shell.vertices;var tris=v.shell.triangles;
            var parents=new Dictionary<Vector3Int,Vector3Int>();
            foreach(var p in pos){var k=Key(p);parents[k]=k;}
            Vector3Int Root(Vector3Int k){
                while(parents[k]!=k){parents[k]=parents[parents[k]];k=parents[k];}
                return k;
            }
            for(int i=0;i<tris.Length;i+=3){
                var a=Root(Key(pos[tris[i]]));parents[Root(Key(pos[tris[i+1]]))]=a;parents[Root(Key(pos[tris[i+2]]))]=a;
            }
            var bounds=new Dictionary<Vector3Int,Bounds>();
            foreach(var p in pos){var k=Root(Key(p));if(!bounds.TryGetValue(k,out var b))b=new Bounds(p,Vector3.zero);b.Encapsulate(p);bounds[k]=b;}
            var hub=DriverCockpit.WheelCenters[model];
            var points=new HashSet<Vector3Int>();
            foreach(var p in pos){
                var b=bounds[Root(Key(p))];
                if((b.center-hub).sqrMagnitude<.00002f&&b.size.x>.38f&&b.size.x<.42f)points.Add(Key(p));
            }
            if(points.Count<12)throw new System.InvalidOperationException("Missing steering wheel on "+v.shell.name);
            foreach(var mesh in new[]{v.shell,v.combined,v.openShell,v.openTraffic}){
                var colors=mesh.colors;var vertices=mesh.vertices;
                for(int i=0;i<vertices.Length;i++)colors[i].r=points.Contains(Key(vertices[i]))?1:0;
                mesh.colors=colors;EditorUtility.SetDirty(mesh);
            }
        }
        AssetDatabase.SaveAssets();
    }
}
