using System.Collections.Generic;
using UnityEngine;

// Where one-way signs belong on a street graph. Placement and clearance live in OneWaySigns.
public static class OneWayPlan
{
    public enum Kind{OneWay,DoNotEnter}
    public sealed class Site{
        public Kind kind;
        public Vector2 junction,travel;
        // Centreline from the junction into the signed arm.
        public List<Vector2> arm;
        public float roadHalf,crossHalf;
    }
    // Generator labels for yards, lots and lanes that carry no street signs.
    static readonly HashSet<string> unsigned=new(){
        "Service lane","Unnamed service road","Parking aisle","Unnamed driveway","Unnamed alley"};
    const float ArmReach=40,ShortConnector=8,RingLength=400,RingTurn=55;
    // Lines meeting at less than this angle continue each other.
    static readonly float Parallel=Mathf.Cos(35*Mathf.Deg2Rad);

    sealed class Arm{
        public StreetGraph.Segment segment;
        public int link;
        public Vector2 direction;
        public List<Vector2> line;
        public bool connector;
    }
    static bool Signed(StreetLine road)=>!string.IsNullOrEmpty(road.name)&&!unsigned.Contains(road.name);
    static float Half(StreetLine road)=>(road.widthMetres>0?road.widthMetres:6)*.5f;

    public static List<Site> Make(StreetGraph graph){
        var sites=new List<Site>();var arms=new List<Arm>();
        for(int junction=0;junction<graph.Nodes.Count;junction++){
            var links=graph.At(junction);
            if(links.Count<2||!AnyOneWay(graph,links))continue;
            var at=graph.Nodes[junction];arms.Clear();
            foreach(int link in links)arms.Add(Walk(graph,junction,link));
            if(arms.Count==2){
                // A two-way street can turn one-way between junctions. Sign that entry too.
                for(int i=0;i<2;i++){
                    var a=arms[i];var other=arms[1-i];
                    if(a.segment.flow!=0&&!a.segment.Leaves(junction)&&other.segment.flow==0&&Signed(a.segment.road)&&!a.connector)
                        sites.Add(New(Kind.DoNotEnter,at,a,-a.direction,Half(other.segment.road)));
                }
                continue;
            }
            var ring=Ring(graph,junction);
            var directions=new List<(Arm arm,Vector2 travel,float cross)>();
            foreach(var a in arms){
                if(a.segment.flow==0||a.connector||!Signed(a.segment.road))continue;
                float cross=0;
                foreach(var b in arms)
                    if(b!=a&&Signed(b.segment.road)&&Mathf.Abs(Vector2.Dot(a.direction,b.direction))<Parallel)cross=Mathf.Max(cross,Half(b.segment.road));
                if(cross==0)continue;
                bool leaving=a.segment.Leaves(junction);
                // Turning against a roundabout is signed by its arrows, without a bar across the ring.
                if(!leaving&&!ring.Contains(a.link))sites.Add(New(Kind.DoNotEnter,at,a,-a.direction,cross));
                var travel=leaving?a.direction:-a.direction;
                // One arrow per travel direction, preferably on the arm a driver may turn into.
                int found=directions.FindIndex(d=>Vector2.Dot(d.travel,travel)>.75f);
                if(found<0)directions.Add((a,travel,cross));
                else if(leaving)directions[found]=(a,travel,cross);
            }
            foreach(var d in directions)sites.Add(New(Kind.OneWay,at,d.arm,d.travel,d.cross));
        }
        return sites;
    }
    static Site New(Kind kind,Vector2 at,Arm a,Vector2 travel,float cross)=>
        new(){kind=kind,junction=at,travel=travel,arm=a.line,roadHalf=Half(a.segment.road),crossHalf=cross};
    static bool AnyOneWay(StreetGraph graph,IReadOnlyList<int> links){
        foreach(int link in links)if(graph.Segments[link].flow!=0)return true;
        return false;
    }
    // Follow one arm through plain survey points as far as the next junction.
    static Arm Walk(StreetGraph graph,int from,int link){
        var arm=new Arm{segment=graph.Segments[link],link=link,line=new List<Vector2>{graph.Nodes[from]}};
        int node=from,next=link;float length=0;
        while(true){
            node=graph.Segments[next].Other(node);
            length+=Vector2.Distance(arm.line[arm.line.Count-1],graph.Nodes[node]);arm.line.Add(graph.Nodes[node]);
            var links=graph.At(node);
            if(length>=ArmReach||node==from||links.Count!=2){
                // Short pieces inside a divided crossing hold no room or need for a sign.
                arm.connector=length<ShortConnector&&links.Count>2;break;
            }
            next=links[0]==next?links[1]:links[0];
        }
        arm.direction=(Along(arm.line,6,out _)-arm.line[0]).normalized;
        return arm;
    }
    public static Vector2 Along(List<Vector2> line,float distance,out Vector2 direction){
        direction=Vector2.up;
        for(int i=1;i<line.Count;i++){
            var step=line[i]-line[i-1];float length=step.magnitude;
            if(length<.001f)continue;
            direction=step/length;
            if(distance<=length||i==line.Count-1)return line[i-1]+direction*Mathf.Clamp(distance,0,length);
            distance-=length;
        }
        return line[line.Count-1];
    }
    public static float Distance(Vector2 p,Vector2 a,Vector2 b){
        var d=b-a;return Vector2.Distance(p,a+d*Mathf.Clamp01(Vector2.Dot(p-a,d)/Mathf.Max(.0001f,d.sqrMagnitude)));
    }
    // At a fork, a post beside the neighbouring carriageway would describe the wrong one.
    public static bool Misleads(StreetGraph graph,Site site,Vector2 post,Vector2 travel){
        float own=float.PositiveInfinity;
        for(int i=1;i<site.arm.Count;i++)own=Mathf.Min(own,Distance(post,site.arm[i-1],site.arm[i]));
        foreach(var s in graph.Segments){
            if(s.flow==0)continue;
            var a=graph.Nodes[s.a];var b=graph.Nodes[s.b];
            if(Distance(post,a,b)<own-.1f&&Vector2.Dot((b-a).normalized*s.flow,travel)<-.7f)return true;
        }
        return false;
    }
    public static float Length(List<Vector2> line){
        float sum=0;for(int i=1;i<line.Count;i++)sum+=Vector2.Distance(line[i-1],line[i]);return sum;
    }
    // Segments of a small one-way circle through this junction: gentle turns that return here.
    static HashSet<int> Ring(StreetGraph graph,int junction){
        var result=new HashSet<int>();var path=new List<int>();
        foreach(int first in graph.At(junction)){
            if(graph.Segments[first].flow==0||!graph.Segments[first].Leaves(junction))continue;
            path.Clear();int node=junction,link=first;float length=0;
            while(link>=0&&length<RingLength){
                path.Add(link);int next=graph.Segments[link].Other(node);
                var heading=graph.Nodes[next]-graph.Nodes[node];length+=heading.magnitude;node=next;
                if(node==junction){result.UnionWith(path);break;}
                link=-1;float gentlest=RingTurn;
                foreach(int option in graph.At(node)){
                    var s=graph.Segments[option];
                    if(s.flow==0||!s.Leaves(node))continue;
                    float turn=Vector2.Angle(heading,graph.Nodes[s.Other(node)]-graph.Nodes[node]);
                    if(turn<gentlest){gentlest=turn;link=option;}
                }
            }
        }
        return result;
    }
}
