using System.Collections;
using System.IO;
using UnityEngine;

public partial class DriveSmoke
{
    IEnumerator StreetFinishCheck(DistrictSession session)
    {
        // Render the same scene twice per pose. Only the renderer under test changes.
        var drops=session.Crowd.Drops;
        var deck=drops.transform.Find("Pavement and wall spatters").GetComponent<MeshRenderer>();
        var pos=session.Car.transform.TransformPoint(new Vector3(4,0,2));
        if(!Physics.Raycast(pos+Vector3.up*4,Vector3.down,out var floor,12,1,QueryTriggerInteraction.Ignore)){
            Debug.LogError("No pavement for visibility check");Application.Quit(7);yield break;
        }
        pos=floor.point;
        drops.Landing(pos,1);
        yield return null;yield return new WaitForEndOfFrame();
        var lens=session.lens;
        Debug.Log($"Stain receiver {floor.collider.name} at {pos}");
        for(int i=0;i<3;i++){
            float reach=i==1?.8f:4.5f;
            var eye=pos+Vector3.up*1.65f+session.Car.transform.right*reach;
            deck.enabled=true;Capture(lens,eye,pos,Path.Combine(folder,"stain-"+i+"-on.jpg"));
            deck.enabled=false;Capture(lens,eye,pos,Path.Combine(folder,"stain-"+i+"-off.jpg"));
        }
        deck.enabled=true;

        var stage=new GameObject("Lettering visibility check");
        stage.transform.position=new Vector3(2000,250,2000);
        var text=new GameObject("Lettering").AddComponent<TextMesh>();
        text.transform.SetParent(stage.transform,false);
        text.text="107";text.fontSize=80;text.characterSize=.08f;text.anchor=TextAnchor.MiddleCenter;
        var ink=WorldLettering.Bind(text);
        var sign=GameObject.CreatePrimitive(PrimitiveType.Quad);
        sign.transform.SetParent(stage.transform,false);sign.transform.localScale=new Vector3(.65f,.35f,1);
        var print=sign.GetComponent<Renderer>();
        var mat=new Material(Resources.Load<Shader>("PrintedSign"));print.sharedMaterial=mat;
        var wall=GameObject.CreatePrimitive(PrimitiveType.Cube);
        wall.transform.SetParent(stage.transform,false);wall.transform.localPosition=Vector3.back*.5f;
        wall.transform.localScale=new Vector3(3,2,.1f);
        var probe=new GameObject("Occlusion probe").AddComponent<Camera>();
        probe.enabled=false;probe.clearFlags=CameraClearFlags.SolidColor;probe.backgroundColor=Color.black;
        probe.cullingMask=1<<29;
        text.gameObject.layer=29;sign.layer=29;wall.layer=29;
        yield return null;
        foreach(bool printed in new[]{false,true}){
            var selected=printed?print:ink;
            ink.enabled=!printed;print.enabled=printed;
            foreach(bool blocked in new[]{false,true}){
                wall.SetActive(blocked);
                foreach(bool enabled in new[]{true,false}){
                    selected.enabled=enabled;
                    Capture(probe,stage.transform.position+Vector3.back*3,stage.transform.position,
                        Path.Combine(folder,$"letter-{printed}-{blocked}-{enabled}.jpg"));
                }
            }
        }
        Destroy(probe.gameObject);Destroy(mat);Destroy(stage);

        int panels=0;float best=float.PositiveInfinity;Vector3 witness=default,normal=default;
        foreach(var filter in session.Furniture.GetComponentsInChildren<MeshFilter>()){
            if(!filter.name.StartsWith("Architectural relief"))continue;
            var mesh=filter.sharedMesh;if(!mesh||!mesh.isReadable)continue;
            var colors=mesh.colors32;var uv=mesh.uv;var v=mesh.vertices;
            for(int i=0;i+3<v.Length;i++){
                if(colors[i].a!=67||Mathf.Abs(uv[i].y-.1f)>.002f||Mathf.Abs(uv[i+1].y-1.03f)>.002f&&Mathf.Abs(uv[i+1].y-.48f)>.002f)continue;
                var side=v[i+3]-v[i];if(side.sqrMagnitude<.6f)continue;
                panels++;
                var center=filter.transform.TransformPoint((v[i]+v[i+2])*.5f);
                float sq=(center-pos).sqrMagnitude;
                if(sq>=best)continue;
                best=sq;witness=center;normal=Vector3.Cross(Vector3.up,filter.transform.TransformDirection(side)).normalized;
            }
        }
        if(panels>0)Capture(lens,witness+normal*5+Vector3.up*1.4f,witness+Vector3.up*1.2f,Path.Combine(folder,"brick-at-street-level.jpg"));
        File.WriteAllText(Path.Combine(folder,"street-finish.txt"),$"location={session.Location.id} catalog={LocationCatalog.All.Count} marks={drops.SurfaceMarks} brickPanels={panels} trafficTarget={session.Traffic.Target}");
    }
}
