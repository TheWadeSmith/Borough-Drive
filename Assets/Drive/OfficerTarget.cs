using UnityEngine;

// The body of a police officer on foot, sized like a pedestrian's standing trigger so bullets and
// vehicles find it the same way. It only reports contact: the host's DriverCareer owns the
// officer's health, and a downed officer is handed to the crowd as an ordinary pedestrian body.
public sealed class OfficerTarget : MonoBehaviour
{
    const float HeadHeight=1.5f;
    DriverCareer career;string key;
    internal static void Attach(GameObject officer,DriverCareer career,string key){
        officer.layer=10;
        var body=officer.AddComponent<Rigidbody>();body.isKinematic=true;body.useGravity=false;
        var volume=officer.AddComponent<CapsuleCollider>();volume.isTrigger=true;volume.radius=.29f;volume.height=1.72f;volume.center=Vector3.up*.88f;
        var target=officer.AddComponent<OfficerTarget>();target.career=career;target.key=key;
    }
    // A bullet that reaches the body. Returns true when it hurt the officer (host only).
    internal bool Shot(Vector3 direction,Vector3 point,int damage,bool peer)=>
        career.OfficerShot(key,direction,point.y-transform.position.y>HeadHeight?CityWalker.MaxHealth:damage,peer);
    void OnTriggerEnter(Collider other)=>Vehicle(other);
    void OnTriggerStay(Collider other)=>Vehicle(other);
    void Vehicle(Collider other){
        var car=other.GetComponentInParent<DriveCar>();
        if(car!=null){career.OfficerStruck(key,car.Body.linearVelocity,car.transform,false);return;}
        if(other.GetComponentInParent<RemoteCoupe>() is RemoteCoupe peer)career.OfficerStruck(key,peer.Velocity,peer.transform,true);
    }
}
