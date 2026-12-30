namespace SyncFlow;

public sealed record RoutingOptions(bool Adaptive=true, int RefreshSeconds=180);
public sealed record LaneView(int Index,string Name,int Active,int Samples,double HeaderMs,double MiBps);
public sealed record HostView(string Host,int Policy,int Last,int Best,string Reason,LaneView[] Lanes);

public sealed partial class ParallelFiles
{
    public const int Automatic=-1, Stock=-2;
    private const int Capacity=64;
    private readonly Dictionary<string,Group> hosts=new(StringComparer.OrdinalIgnoreCase);
    private readonly RoutingOptions routing;
    private readonly TimeProvider clock;
    private sealed class Sample
    {
        public int Count,Active;
        public long Measured;
        public double Header,MsPerMiB;
        public void Observe(long now,double header,double total,long bytes)
        {
            static double Blend(double old,double fresh)=>old==0?fresh:old*.65+fresh*.35;
            Header=Blend(Header,Math.Max(.1,header));
            if(bytes>=65536)MsPerMiB=Blend(MsPerMiB,Math.Max(1,total-header)*1048576d/bytes);
            Measured=now;
            Count++;
        }
    }
    private sealed class Group(int count)
    {
        public readonly Sample[] Data=Enumerable.Range(0,count).Select(_=>new Sample()).ToArray();
        public int Policy=Automatic,Last=-1;
        public long Touched;
        public string Reason="等待新文件";
    }
    private readonly record struct Pick(Group Group,int Index);

    // Called under gate. Unknown throughput gets a neutral estimate across measured lanes.
    private int Choose(Group group,long now,bool report)
    {
        int cold=-1,available=-1,preferred=-1;
        double low=double.PositiveInfinity,sum=0;
        int measured=0;
        foreach(var s in group.Data)
            if(s.MsPerMiB>0){sum+=s.MsPerMiB;measured++;}
        double typical=measured>0?sum/measured:0;
        int least=Lanes.Min(l=>l.Active);
        for(int j=0;j<Lanes.Length;j++)
        {
            int i=(next+j)%Lanes.Length;
            Sample s=group.Data[i];
            int busy=Lanes[i].Active;
            if(available<0||busy<Lanes[available].Active)available=i;
            if(s.Active==0 && (s.Count==0||clock.GetElapsedTime(s.Measured,now).TotalSeconds>=routing.RefreshSeconds))
            {
                if(cold<0||busy<Lanes[cold].Active||
                    (busy==Lanes[cold].Active&&s.Measured<group.Data[cold].Measured))cold=i;
            }
            if(s.Count==0||(!report&&busy>least+1))continue;
            double score=(s.Header+(s.MsPerMiB>0?s.MsPerMiB:typical))*(report?1:1+busy);
            if(score<low){low=score;preferred=i;}
        }
        if(report)return preferred;
        if(!routing.Adaptive){group.Reason="均衡分配";return available;}
        if(cold>=0&&Lanes[cold].Active==least){
            group.Reason=group.Data[cold].Count==0?"首次采样":"更新样本";
            return cold;
        }
        if(preferred<0||Lanes[preferred].Active>least&&group.Data[available].Count==0){
            group.Reason="并行分配";
            return available;
        }
        group.Reason="按实测速率、响应和负载分配";
        return preferred;
    }
    private Pick? Reserve(string host)
    {
        lock(gate)
        {
            if(ended)return null;
            if(!hosts.TryGetValue(host,out var g))
            {
                if(hosts.Count>=Capacity){
                    var victim=hosts.Where(x=>x.Value.Policy==Automatic&&x.Value.Data.All(s=>s.Active==0))
                        .MinBy(x=>x.Value.Touched);
                    if(victim.Key==null)return null;
                    hosts.Remove(victim.Key);
                }
                hosts.Add(host,g=new Group(Lanes.Length));
            }
            g.Touched=clock.GetTimestamp();
            if(g.Policy==Stock){g.Last=Stock;g.Reason="原版下载";return null;}
            int i=g.Policy==Automatic?Choose(g,g.Touched,false):g.Policy;
            if(g.Policy>=0)g.Reason="手动固定";
            g.Last=i;
            g.Data[i].Active++;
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
    public bool ResetHost(string host)
    {
        lock(gate){
            if(ended||!hosts.TryGetValue(host,out var g))return false;
            // Outstanding responses keep the old group so their samples cannot leak into the reset.
            hosts[host]=new Group(Lanes.Length){Policy=g.Policy,Touched=clock.GetTimestamp()};
            return true;
        }
    }
    public HostView[] Snapshot()
    {
        lock(gate){
            return hosts.Select(pair=>{
                var g=pair.Value;
                int best=g.Data.All(s=>s.Count>0)?Choose(g,clock.GetTimestamp(),true):-1;
                return new HostView(pair.Key,g.Policy,g.Last,best,g.Reason,g.Data.Select((s,i)=>
                    new LaneView(i,Lanes[i].Name,s.Active,s.Count,Math.Round(s.Header,1),
                        s.MsPerMiB>0?Math.Round(1000/s.MsPerMiB,2):0)).ToArray());
            }).ToArray();
        }
    }
}
