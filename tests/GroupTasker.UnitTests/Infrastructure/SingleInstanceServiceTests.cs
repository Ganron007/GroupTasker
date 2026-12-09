using System.IO.Pipes;
using System.Text;
using GroupTasker.Domain.Logging;
using GroupTasker.Infrastructure.Shell;

namespace GroupTasker.UnitTests.Infrastructure;

public class SingleInstanceServiceTests
{
    [Fact]
    public async Task TryActivate_DeliversGroupNameToListener()
    {
        await using var server = new SingleInstanceService(NullLogger.Instance);
        var received = new TaskCompletionSource<string>();
        server.OnShowGroup += name => received.TrySetResult(name);
        server.Start();

        // Give the listener a moment to create its pipe instance.
        await Task.Delay(300);

        var delivered = false;
        for (var i = 0; i < 10 && !delivered; i++)
        {
            delivered = SingleInstanceService.TryActivate("MyGroup", NullLogger.Instance, connectTimeoutMs: 300);
            if (!delivered) await Task.Delay(120);
        }

        Assert.True(delivered);
        var name = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("MyGroup", name);
    }

    [Fact]
    public async Task StalledClient_DoesNotBlockNextClient()
    {
        await using var server = new SingleInstanceService(NullLogger.Instance);
        var received = new TaskCompletionSource<string>();
        server.OnShowGroup += name => received.TrySetResult(name);
        server.Start();
        await Task.Delay(300);

        // Connect and stall mid-header: the old sequential listener would
        // block on this client forever and drop every later click.
        var pipeName = "GroupTasker-Launcher-" +
            System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
        using (var stalled = new NamedPipeClientStream(".", pipeName, PipeDirection.Out))
        {
            var connected = false;
            for (var i = 0; i < 15 && !connected; i++)
            {
                try { stalled.Connect(300); connected = true; }
                catch (TimeoutException) { await Task.Delay(120); }
            }
            Assert.True(connected, "stalled client could not connect to the test listener");
            stalled.Write(new byte[] { 0x01, 0x02 }, 0, 2);
            stalled.Flush();

            var delivered = false;
            for (var i = 0; i < 15 && !delivered; i++)
            {
                delivered = SingleInstanceService.TryActivate("LaterGroup", NullLogger.Instance, connectTimeoutMs: 300);
                if (!delivered) await Task.Delay(120);
            }

            Assert.True(delivered);
            var name = await received.Task.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.Equal("LaterGroup", name);
        }
    }

    [Fact]
    public async Task DisposeAsync_Twice_DoesNotThrow()
    {
        var server = new SingleInstanceService(NullLogger.Instance);
        server.Start();
        server.Start(); // idempotent: must not spawn a competing listener

        await server.DisposeAsync();
        await server.DisposeAsync();
    }

    [Fact]
    public void TryActivate_OversizedPayload_ReturnsFalseWithoutConnecting()
    {
        var huge = new string('x', SingleInstanceServiceMaxPayloadForTest);
        Assert.False(SingleInstanceService.TryActivate(huge, NullLogger.Instance, connectTimeoutMs: 100));
    }

    // MaxPayloadBytes is private (4 KiB) in SingleInstanceService; send
    // comfortably more than that.
    private const int SingleInstanceServiceMaxPayloadForTest = 8192;
}
