using System;
using UnityEngine;

public static class OpenRoadCheck {
    [Serializable] private class Header { public string trafficMode = ""; }

    public static bool TrafficReady(DistrictSession session) {
        if (session.Traffic.Travelled > 0) return true;
        if (session.Location.area == null || session.Traffic.Count != 0) return false;
        var header = JsonUtility.FromJson<Header>(session.Location.Load<TextAsset>("Streets").text);
        var circuits = JsonUtility.FromJson<CircuitSet>(session.Location.Load<TextAsset>("TrafficRoutes").text);
        bool emptyThroughRoad = header.trafficMode == "open district" && circuits.routes != null && circuits.routes.Length == 0;
        if (emptyThroughRoad) Debug.Log("CREATE AREA CHECK: open public through road, zero authored circuits and no simulated vehicles. Ground contact and player motion are required.");
        return emptyThroughRoad;
    }
}
