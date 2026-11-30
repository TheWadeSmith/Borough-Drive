using UnityEngine;
using W=FootDriver.Weapon;

public sealed class FirearmView
{
    readonly Transform anchor;
    readonly GameObject[] props=new GameObject[7];
    readonly Vector3[] tips=new Vector3[7];
    readonly float[] lengths={.24f,.51f,.75f,.84f,.94f,1.04f,.94f};
    int active=-1;
    public Vector3 Muzzle=>anchor.TransformPoint(tips[active]);
    public FirearmView(Transform hand){
        anchor=new GameObject("Weapon grip").transform;
        anchor.SetParent(hand,false);
    }
    public void Hide(){if(active>=0)props[active].SetActive(false);active=-1;}
    public Vector3 Pose(W weapon,Transform grip){
        int slot=StreetArsenal.Index(weapon);
        if(slot!=active){Hide();active=slot;}
        if(!props[slot]){
            var holder=new GameObject(StreetArsenal.AssetNames[slot]+" equipped");holder.transform.SetParent(anchor,false);
            var item=Object.Instantiate(StreetArsenal.Current.models[slot],holder.transform,false);
            props[slot]=holder;
            var render=item.GetComponentInChildren<MeshRenderer>();
            var bounds=render.GetComponent<MeshFilter>().sharedMesh.bounds;
            var extent=Vector3.Scale(bounds.size,render.transform.lossyScale);
            int axis=Mathf.Abs(extent.x)>Mathf.Abs(extent.z)?0:2;
            // The pack's world pickups rest on their side, with the muzzle toward -X.
            var localForward=axis==0?Vector3.left:Vector3.forward;
            var localUp=axis==0?Vector3.forward:Vector3.up;
            var frame=Quaternion.LookRotation(item.transform.InverseTransformDirection(render.transform.TransformDirection(localForward)),
                item.transform.InverseTransformDirection(render.transform.TransformDirection(localUp)));
            item.transform.localRotation=Quaternion.Inverse(frame);
            // Normalize the world-pickup model to the suited avatar.
            var center=holder.transform.InverseTransformPoint(render.bounds.center);
            float span=Mathf.Max(.001f,Mathf.Abs(extent[axis])/Mathf.Max(.001f,anchor.lossyScale.x));
            float scale=lengths[slot]/span;item.transform.localScale*=scale;
            item.transform.localPosition=-center*scale+new Vector3(0,slot==0?.033f:.055f,lengths[slot]*(slot==0?.10f:.135f));
            tips[slot]=new Vector3(0,.07f,lengths[slot]*(slot==0?.60f:.635f));
        }
        props[active].SetActive(true);
        anchor.SetPositionAndRotation(grip.position,grip.rotation);
        return anchor.TransformPoint(new Vector3(0,-.018f,lengths[slot]*.31f));
    }
}
