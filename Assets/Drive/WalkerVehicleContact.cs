using UnityEngine;

// Multiple limb contacts with the same car count as one encounter in CityWalker.
public sealed class WalkerVehicleContact : MonoBehaviour
{
    public CityWalker Walker { private get; set; }
    void OnCollisionEnter(Collision contact)=>Vehicle(contact);
    void OnCollisionStay(Collision contact)=>Vehicle(contact);
    void Vehicle(Collision contact)
    {
        var body=contact.rigidbody;
        if (!body || Walker.State!=CityWalker.Motion.Fallen) return;
        if (body.TryGetComponent<DriveCar>(out var car))
            Walker.Impact(car.Body.linearVelocity,car.transform);
        else if (body.TryGetComponent<RemoteCoupe>(out var peer))
            Walker.Impact(peer.Velocity,peer.transform);
    }
}
