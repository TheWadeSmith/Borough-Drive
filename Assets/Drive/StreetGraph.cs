using System.Collections.Generic;
using UnityEngine;

// Road centrelines joined at shared survey points, each with its legal direction of travel.
// Roads without a recorded direction, including every road in older saved districts, are two-way.
public sealed class StreetGraph
{
    public readonly struct Segment{
        public readonly int a,b,flow;
        public readonly StreetLine road;
        public Segment(int a,int b,StreetLine road){this.a=a;this.b=b;this.road=road;flow=road.oneway;}
        public int Other(int node)=>node==a?b:a;
        // Flow is +1 from a to b, -1 from b to a and 0 both ways.
        public bool Leaves(int node)=>flow==0||(node==a)==(flow>0);
    }
    public readonly struct Snap{
        public readonly int segment;
        public readonly float t;
        public readonly Vector2 pos;
        public Snap(int segment,float t,Vector2 pos){this.segment=segment;this.t=t;this.pos=pos;}
    }
    // Close enough to a survey point to leave or reach it from any permitted side.
    const float AtNode=.5f;
    readonly List<Vector2> nodes=new();
    readonly List<Segment> segments=new();
    readonly List<List<int>> links=new();
    readonly Dictionary<Vector2Int,int> keys=new();
    readonly Dictionary<Vector2,int> exactKeys;
    readonly DistrictBoundary.RoadClipper clipper;
    readonly bool[] connected;
    public IReadOnlyList<Vector2> Nodes=>nodes;
    public IReadOnlyList<Segment> Segments=>segments;
    public IReadOnlyList<int> At(int node)=>links[node];

    public StreetGraph(StreetLine[] roads):this(roads,null){}
    internal StreetGraph(StreetLine[] roads,DistrictBoundary.RoadClipper clipper){
        this.clipper=clipper;
        if(clipper!=null)exactKeys=new Dictionary<Vector2,int>();
        var clipped=new List<(Vector2 a,Vector2 b)>();
        foreach(var road in roads){
            if(road.points==null||road.points.Length<2)continue;
            for(int j=1;j<road.points.Length;j++){
                var a=road.points[j-1];var b=road.points[j];
                if(clipper==null)AddSegment(a,b,road);
                else{
                    clipper.Clip(a,b,clipped);
                    foreach(var span in clipped)AddSegment(span.a,span.b,road);
                }
            }
        }
        connected=LegalCore();
    }
    void AddSegment(Vector2 from,Vector2 to,StreetLine road){
        int a=Node(from),b=Node(to);
        if(a==b)return;
        links[a].Add(segments.Count);links[b].Add(segments.Count);segments.Add(new Segment(a,b,road));
    }
    int Node(Vector2 p){
        if(exactKeys!=null){
            // Nearby points on opposite sides of a thin notch are not a junction.
            if(exactKeys.TryGetValue(p,out int exact))return exact;
            exactKeys.Add(p,nodes.Count);
            nodes.Add(p);links.Add(new List<int>());return nodes.Count-1;
        }
        var key=Vector2Int.RoundToInt(p*2);
        if(keys.TryGetValue(key,out int n))return n;
        n=nodes.Count;keys[key]=n;nodes.Add(p);links.Add(new List<int>());return n;
    }
    // Metres of extra distance a road is worth when it runs the way a car is already pointing.
    const float HeadingReach=5;
    // With a heading, a road the car can legally follow that way beats a slightly nearer one it
    // cannot, so a crossing one-way street does not capture the route inside a junction.
    public Snap Nearest(Vector2 p,Vector2 heading=default,bool connectedOnly=false){
        float best=float.PositiveInfinity;var found=new Snap(-1,0,default);
        if(clipper!=null&&!clipper.Contains(p))return found;
        bool facing=heading.sqrMagnitude>.01f;if(facing)heading.Normalize();
        for(int i=0;i<segments.Count;i++){
            if(connectedOnly&&!Connected(i))continue;
            var a=nodes[segments[i].a];var d=nodes[segments[i].b]-a;float t=Mathf.Clamp01(Vector2.Dot(p-a,d)/d.sqrMagnitude);
            var q=a+t*d;float dist=(q-p).magnitude;if(dist>=best)continue;
            if(facing){
                float along=Vector2.Dot(heading,d.normalized);int flow=segments[i].flow;
                dist+=HeadingReach*(1-Mathf.Clamp01(flow==0?Mathf.Abs(along):along*flow));
                if(dist>=best)continue;
            }
            if(clipper!=null&&!clipper.Covers(p,q))continue;
            best=dist;found=new Snap(i,t,q);
        }
        return found;
    }
    // True where a driver can arrive and leave again without breaking a one-way rule: both ends
    // sit in the largest mutually reachable part of that stretch of the road network.
    public bool Connected(int segment)=>segment>=0&&connected[segments[segment].a]&&connected[segments[segment].b];

    // Shortest drive between two road positions. Returns null when the roads are not joined at all.
    public List<Vector2> Path(Snap from,Snap to,bool obeyDirection,out float wrongWay){
        var search=new Search(this,from,obeyDirection);
        return search.To(to,out wrongWay,out _,out int finish)?search.Points(to,finish):null;
    }
    // Drives from one position, reusable for many destinations. Generated GPS
    // requires a legal direction. Built-in guidance retains its legacy fallback.
    public sealed class Search{
        readonly StreetGraph graph;
        readonly bool obey;
        readonly Dictionary<int,(float wrong,float length)> costs=new();
        readonly Dictionary<int,int> parent=new();
        readonly SortedSet<(float wrong,float length,int id)> queue=new();
        readonly HashSet<int> settled=new();
        public Snap Start {get;}
        public Search(StreetGraph graph,Snap from,bool obeyDirection){
            this.graph=graph;Start=from;obey=obeyDirection;
            if(from.segment<0)return;
            var s=graph.segments[from.segment];
            float span=graph.Span(s),back=from.t*span,ahead=span-back;
            // A partial segment toward one end is travelled away from the other.
            Reach(s.a,Penalty(s,s.b,back),back,-1);Reach(s.b,Penalty(s,s.a,ahead),ahead,-1);
        }
        // Wrong-way distance of travelling part of a segment away from the 'leaving' end.
        float Penalty(Segment s,int leaving,float length){
            if(!obey||s.Leaves(leaving))return 0;
            if(graph.clipper!=null)return length==0?0:float.PositiveInfinity;
            return length<AtNode?0:length;
        }
        void Reach(int id,float wrong,float length,int previous){
            if(float.IsPositiveInfinity(wrong))return;
            if(costs.TryGetValue(id,out var old)){
                if((wrong,length).CompareTo(old)>=0)return;
                queue.Remove((old.wrong,old.length,id));
            }
            costs[id]=(wrong,length);parent[id]=previous;queue.Add((wrong,length,id));
        }
        // finish is the last survey point before the destination, or -1 along the first segment.
        public bool To(Snap to,out float wrongWay,out float length,out int finish){
            wrongWay=0;length=float.PositiveInfinity;finish=-1;
            if(Start.segment<0||to.segment<0)return false;
            var shortest=(wrong:float.PositiveInfinity,length:float.PositiveInfinity);int last=-1;
            var end=graph.segments[to.segment];
            float width=graph.Span(end),head=to.t*width,tail=width-head;
            if(Start.segment==to.segment){
                float delta=(to.t-Start.t)*width,direct=Mathf.Abs(delta);
                shortest=(Penalty(end,delta>0?end.a:end.b,direct),direct);
            }
            void Arrive(int id){
                if(!settled.Contains(id))return;
                (float wrong,float length) leg;
                if(id==end.a)leg=(Penalty(end,end.a,head),head);
                else if(id==end.b)leg=(Penalty(end,end.b,tail),tail);
                else return;
                var total=(wrong:costs[id].wrong+leg.wrong,length:costs[id].length+leg.length);
                if(total.CompareTo(shortest)<0){last=id;shortest=total;}
            }
            // Points settled for an earlier destination already carry their final cost.
            Arrive(end.a);Arrive(end.b);
            while(queue.Count>0){
                var next=queue.Min;if((next.wrong,next.length).CompareTo(shortest)>=0)break;
                queue.Remove(next);settled.Add(next.id);Arrive(next.id);
                foreach(int link in graph.links[next.id]){
                    var s=graph.segments[link];int id=s.Other(next.id);
                    if(settled.Contains(id))continue;
                    float step=graph.Span(s);
                    Reach(id,next.wrong+Penalty(s,next.id,step),next.length+step,next.id);
                }
            }
            if(float.IsPositiveInfinity(shortest.wrong)||float.IsPositiveInfinity(shortest.length))return false;
            wrongWay=shortest.wrong;length=shortest.length;finish=last;return true;
        }
        public List<Vector2> Points(Snap to,int finish){
            var points=new List<Vector2>{to.pos};
            for(int n=finish;n>=0;n=parent[n])points.Add(graph.nodes[n]);
            points.Add(Start.pos);points.Reverse();return points;
        }
    }
    float Span(Segment s)=>Vector2.Distance(nodes[s.a],nodes[s.b]);
    // The largest strongly connected set within each separately joined piece of the road map.
    // Two-way roads make the whole piece mutually reachable.
    bool[] LegalCore(){
        int count=nodes.Count;
        var order=new List<int>(count);var seen=new bool[count];var stack=new Stack<(int node,int link)>();
        for(int root=0;root<count;root++){
            if(seen[root])continue;
            seen[root]=true;stack.Push((root,0));
            while(stack.Count>0){
                var (node,link)=stack.Pop();
                if(link==links[node].Count){order.Add(node);continue;}
                stack.Push((node,link+1));
                var s=segments[links[node][link]];int next=s.Other(node);
                if(s.Leaves(node)&&!seen[next]){seen[next]=true;stack.Push((next,0));}
            }
        }
        // Reverse pass: collect each strong set in finishing order.
        var strong=new int[count];System.Array.Fill(strong,-1);var sizes=new List<int>();var open=new Stack<int>();
        for(int i=count-1;i>=0;i--){
            if(strong[order[i]]>=0)continue;
            int id=sizes.Count;sizes.Add(0);strong[order[i]]=id;open.Push(order[i]);
            while(open.Count>0){
                int node=open.Pop();sizes[id]++;
                foreach(int link in links[node]){
                    var s=segments[link];int next=s.Other(node);
                    if(strong[next]<0&&s.Leaves(next)){strong[next]=id;open.Push(next);}
                }
            }
        }
        var result=new bool[count];var visited=new bool[count];var piece=new List<int>();
        for(int root=0;root<count;root++){
            if(visited[root])continue;
            piece.Clear();piece.Add(root);visited[root]=true;int best=strong[root];
            for(int i=0;i<piece.Count;i++){
                int node=piece[i];if(sizes[strong[node]]>sizes[best])best=strong[node];
                foreach(int link in links[node]){int next=segments[link].Other(node);if(!visited[next]){visited[next]=true;piece.Add(next);}}
            }
            foreach(int node in piece)result[node]=strong[node]==best;
        }
        return result;
    }
}
