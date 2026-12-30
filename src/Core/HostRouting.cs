namespace SyncFlow;

// The plan is a snapshot of explicit tests. File completions never modify it.
public sealed record HostRoute(int Index, int HeaderMs, double MiBps);
public sealed record RoutingOptions(IReadOnlyDictionary<string,HostRoute>? Routes=null);
public sealed record LaneView(int Index,string Name,int Active,int Samples,double HeaderMs,double MiBps);
public sealed record HostView(string Host,int Policy,int Last,int Best,string Reason,LaneView[] Lanes);

public sealed partial class ParallelFiles
{
    public const int Automatic=-1, Stock=-2;
    internal const int Capacity=64;
    private readonly Dictionary<string,Group> hosts=new(StringComparer.OrdinalIgnoreCase);
    private readonly bool tested;
    private readonly TimeProvider clock;
    private sealed class Group(int count,HostRoute? route)
    {
        public readonly HostRoute? Route=route;
        public readonly int[] Busy=new int[count];
        public int Policy=Automatic,Last=-1;
        public long Touched;
        public string Reason=route==null?"等待新文件":"月海测速已固定";
    }
    private readonly record struct Pick(Group Group,int Index);
    private Pick? Reserve(string host)
    {
        lock(gate)
        {
            if(ended)return null;
            if(!hosts.TryGetValue(host,out var g))
            {
                if(hosts.Count>=Capacity){
                    var victim=hosts.Where(x=>x.Value.Route==null&&x.Value.Policy==Automatic&&x.Value.Busy.All(n=>n==0))
                        .MinBy(x=>x.Value.Touched);
                    if(victim.Key==null)return null;
                    hosts.Remove(victim.Key);
                }
                hosts.Add(host,g=new Group(Lanes.Length,null));
            }
            g.Touched=clock.GetTimestamp();
            if(g.Policy==Stock || (g.Policy==Automatic && tested && g.Route==null)){
                g.Last=Stock;
                g.Reason=g.Policy==Stock?"原版下载":"未通过测速，走原版";
                return null;
            }
            int i;
            if(g.Policy>=0){i=g.Policy;g.Reason="手动固定";}
            else if(g.Route!=null){i=g.Route.Index;g.Reason="月海测速已固定";}
            else {
                i=next;
                for(int j=1;j<Lanes.Length;j++){
                    int k=(next+j)%Lanes.Length;
                    if(Lanes[k].Active<Lanes[i].Active)i=k;
                }
                g.Reason="手动分流，按忙闲分配";
            }
            g.Last=i;
            g.Busy[i]++;
            next=(i+1)%Lanes.Length;
            Lanes[i].Active++;
            Eligible++;
            Peak=Math.Max(Peak,Lanes.Count(l=>l.Active>0));
            return new Pick(g,i);
        }
    }
    public bool SetPolicy(string host,int policy)
    {
        lock(gate){
            if(ended||policy<Stock||policy>=Lanes.Length||!hosts.TryGetValue(host,out var g))return false;
            g.Policy=policy;
            return true;
        }
    }
    public HostView[] Snapshot()
    {
        lock(gate){
            return hosts.Select(pair=>{
                var g=pair.Value;
                return new HostView(pair.Key,g.Policy,g.Last,g.Route?.Index??-1,g.Reason,g.Busy.Select((busy,i)=>
                    g.Route is {} r && r.Index==i ? new LaneView(i,Lanes[i].Name,busy,2,r.HeaderMs,r.MiBps)
                      : new LaneView(i,Lanes[i].Name,busy,0,0,0)).ToArray());
            }).ToArray();
        }
    }
}
