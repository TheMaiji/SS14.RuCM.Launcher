using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using SS14.Launcher.Models;

namespace SS14.Launcher.Tests;

[TestFixture]
public sealed class LauncherInfoStartupTest
{
    [Test]
    public async Task UnresponsiveMetadataDoesNotBlockStartup()
    {
        using var handler = new HeldResponse();
        using var client = new HttpClient(handler);
        var manager = new LauncherInfoManager(client, TimeSpan.FromMilliseconds(150));
        try
        {
            manager.Initialize();
            await manager.LoadTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(manager.Model, Is.Null);
        }
        finally
        {
            handler.Pending.TrySetCanceled();
        }
    }

    [Test]
    public async Task CompatibilityRulesStillApplyWhenOptionalMetadataIsMissing()
    {
        using var client = new HttpClient(new ImmediateResponse());
        var manager = new LauncherInfoManager(client);
        manager.Initialize();
        await manager.LoadTask.WaitAsync(TimeSpan.FromSeconds(5));
        var metadata = manager.Model;
        Assert.That(metadata, Is.Not.Null);
        Assert.That(LauncherInfoManager.IsVersionAllowed(metadata!, new Version(0, 40, 4)), Is.False);
        Assert.That(manager.GetRandomMessage(), Is.Null);
    }

    private sealed class HeldResponse : HttpMessageHandler
    {
        public TaskCompletionSource<HttpResponseMessage> Pending { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Pending.Task;
    }

    private sealed class ImmediateResponse : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"minVersion":"0.40.0","blockedVersions":["0.40.4"]}""")
            });
    }
}
