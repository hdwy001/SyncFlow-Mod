using System.Net;
namespace SyncFlow;
internal sealed class Fixture(Func<Uri,HttpResponseMessage> create) :HttpMessageHandler
{
    public int Calls;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token){
        Calls++;
        return Task.FromResult(create(request.RequestUri!));
    }
}
