using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using MidiBard.BardSync;
using MidiBard.BardSync.Link;

using ZuneCommon.Web;

namespace MidiBard.Tests.BardSync;

/// <summary>A host and remote clients over a real WebSocket, each computer with its own clock.</summary>
public sealed class SyncLinkTests : IDisposable
{
    private const double ToleranceMs = 15;

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"midibard-link-{Guid.NewGuid():N}");
    private readonly SyncLinkHost _host = new(() => SyncClock.NowMs, "HOST");
    private readonly ConcurrentQueue<SyncMessage> _atHost = new();
    private readonly HttpServer _server;

    public SyncLinkTests()
    {
        Directory.CreateDirectory(_root);
        _host.Received += _atHost.Enqueue;
        var router = new HttpRouter().MapWebSocket(SyncLinkHost.Route, _host.HandleAsync, _host.Authorizer);
        _server = new HttpServer(router, new HttpServerOptions());
        _server.Start();
        _host.Share();
    }

    private SyncInvite Invite => new($"http://127.0.0.1:{_server.Port}", _host.Key ?? "");

    private sealed class Remote : IDisposable
    {
        public ConcurrentQueue<SyncMessage> Inbox { get; } = new();
        public SyncLinkClient Client { get; }
        public SyncSongStore Songs { get; }
        public int SongsReceived;

        public Remote(SyncInvite invite, ulong cid, string machine, double offsetMs, string folder)
        {
            Songs = new SyncSongStore(() => folder, () => [], _ => true);
            Client = new SyncLinkClient(
                invite, new SyncMember { Cid = cid, Name = $"Bard {cid}", MachineId = machine }, () => SyncClock.NowMs + offsetMs, Inbox.Enqueue,
                offer => new SyncSongReply(offer.Hash, Songs.Find(offer.Hash, offer.FileName, offer.Size) != null ? SyncSongState.AlreadyThere : SyncSongState.Wanted),
                song =>
                {
                    System.Threading.Interlocked.Increment(ref SongsReceived);
                    return Songs.Save(song);
                });
        }

        public void Dispose() => Client.Dispose();
    }

    private Remote Connect(ulong cid, string machine = "B", double offsetMs = 0, SyncInvite? invite = null)
        => new(invite ?? Invite, cid, machine, offsetMs, Path.Combine(_root, machine));

    private Task Ready(int count) => Until(() => _host.Remotes.Count(r => r.Ready) == count);

    [Fact]
    public async Task InstantsArriveOnTheClockOfEachComputer()
    {
        using var b = Connect(2, "B", offsetMs: 5_000_000);
        using var c = Connect(3, "C", offsetMs: -700_000);
        await Ready(2);

        _host.Forward(new SyncMessage { SessionId = "s", Session = new SyncSession { Id = "s", HostCid = 1, State = SyncPlayState.Playing, TimeZeroMs = 10_000 } });
        var atB = await Next(b, m => m.Session != null);
        var atC = await Next(c, m => m.Session != null);
        atB.Session!.TimeZeroMs.ShouldBe(5_010_000, ToleranceMs);
        atC.Session!.TimeZeroMs.ShouldBe(-690_000, ToleranceMs);

        // B opens a send session: the host and C get it on their clocks, and what C measured comes back to the same start
        b.Client.Send(new SyncMessage { SessionId = "s", Opening = new SyncOpening { Entity = 7, StartMs = 5_020_000 } });
        var atHost = await Next(_atHost, m => m.Opening != null);
        atHost.Opening!.StartMs.ShouldBe(20_000, ToleranceMs);
        var opening = (await Next(c, m => m.Opening != null)).Opening!;
        opening.StartMs.ShouldBe(-680_000, 2 * ToleranceMs);

        c.Client.Send(new SyncMessage { SessionId = "s", Arrival = new SyncArrival { Entity = 7, StartMs = opening.StartMs, ArrivalMs = opening.StartMs + 745 } });
        var arrival = (await Next(_atHost, m => m.Arrival != null)).Arrival!;
        arrival.StartMs.ShouldBe(atHost.Opening.StartMs, 0.01);
        arrival.ArrivalMs.ShouldBe(arrival.StartMs + 745, 0.01);

        _host.Forward(new SyncMessage { SessionId = "s", Anchor = new SyncAnchor { Entity = 7, StartMs = arrival.StartMs, ArrivalMs = arrival.ArrivalMs, ReferenceMs = 925 } });
        var anchor = (await Next(b, m => m.Anchor != null)).Anchor!;
        anchor.StartMs.ShouldBe(5_020_000, 0.01);
        anchor.ArrivalMs.ShouldBe(5_020_745, 0.01);
        anchor.ReferenceMs.ShouldBe(925);
    }

    [Fact]
    public async Task ARemoteSpeaksOnlyForItselfAndCanNotChangeTheSession()
    {
        using var b = Connect(2);
        await Ready(1);

        b.Client.Send(new SyncMessage { SessionId = "s", Session = new SyncSession { Id = "s", Epoch = 99 } });
        b.Client.Send(new SyncMessage { SessionId = "s", Anchor = new SyncAnchor { Entity = 7 } });
        b.Client.Send(new SyncMessage { Members = new SyncMembers { FromCid = 2 } });
        b.Client.Send(new SyncMessage { SessionId = "s", Status = new SyncBardStatus { Cid = 1, Problem = new string('x', 5000) } });

        var status = await Next(_atHost, _ => true);
        status.Status!.Cid.ShouldBe(2ul);
        status.Status.Problem.Length.ShouldBeLessThan(500);
        _atHost.ShouldBeEmpty();
    }

    [Fact]
    public async Task ThePathsOfTheHostAreNotSent()
    {
        using var b = Connect(2);
        await Ready(1);

        _host.Forward(new SyncMessage { Session = new SyncSession { Id = "s", FilePath = @"C:\Users\someone\Music\Song.mid" } });

        (await Next(b, m => m.Session != null)).Session!.FilePath.ShouldBe("Song.mid");
    }

    [Fact]
    public async Task EveryoneKnowsWhoTakesPart()
    {
        _host.SetLocals(1, [new SyncMember { Cid = 1, Name = "Host", MachineId = "HOST" }]);
        using var b = Connect(2);
        using var c = Connect(3, "C");
        await Ready(2);

        (await Next(b, m => m.Members?.Members.Count == 3)).Members!.Members.Select(m => m.Cid).ShouldBe(new ulong[] { 1, 2, 3 }, ignoreOrder: true);
        c.Dispose();
        await Next(b, m => m.Members?.Members.Count == 2);
        _host.Remotes.Count.ShouldBe(1);
    }

    [Fact]
    public async Task WrongKeysAndClientsOfTheHostComputerAreRefused()
    {
        using var wrong = Connect(2, invite: Invite with { Key = "nope" });
        using var same = Connect(3, "HOST");

        await Until(() =>
        {
            wrong.Client.Check();
            return wrong.Client.Refusal != null && same.Client.Refusal != null;
        });
        _host.Remotes.ShouldBeEmpty();
    }

    [Fact]
    public async Task StoppingTheSharingEndsTheConnectionsAndTheInvite()
    {
        var old = Invite;
        using var b = Connect(2);
        await Ready(1);

        _host.Stop();
        await Until(() => b.Client.Refusal != null && _host.Remotes.Count == 0);

        _host.Share();
        _host.Key.ShouldNotBe(old.Key);
        using var late = Connect(4, invite: old);
        await Until(() =>
        {
            late.Client.Check();
            return late.Client.Refusal != null;
        });
    }

    [Fact]
    public async Task AnUnreachableAddressIsExplained()
    {
        // A free port that nothing listens on
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        using var b = Connect(2, invite: new SyncInvite($"http://127.0.0.1:{port}", "key"));

        await Until(() => b.Client.StatusText.StartsWith("Could not reach"));
        b.Client.Refusal.ShouldBeNull();
    }

    [Fact]
    public async Task SongsAreSentOncePerComputer()
    {
        var path = Path.Combine(_root, "My Song.mid");
        var data = Enumerable.Range(0, 300_000).Select(i => (byte)(i * 7)).ToArray();
        await File.WriteAllBytesAsync(path, data);
        using var b1 = Connect(2);
        using var b2 = Connect(3);
        using var c = Connect(4, "C");
        await Ready(3);

        await _host.SendSongsAsync([path, Path.Combine(_root, "missing.mid")]);

        _host.Transfers.Count.ShouldBe(4);
        _host.Transfers.Where(t => t.FileName == "My Song.mid").ShouldAllBe(t => t.State == SyncSongState.Saved);
        _host.Transfers.Where(t => t.FileName == "missing.mid").ShouldAllBe(t => t.State == SyncSongState.Failed);
        (b1.SongsReceived + b2.SongsReceived).ShouldBe(1);
        File.ReadAllBytes(Path.Combine(_root, "B", "My Song.mid")).ShouldBe(data);
        File.ReadAllBytes(Path.Combine(_root, "C", "My Song.mid")).ShouldBe(data);

        await _host.SendSongsAsync([path]);
        _host.Transfers.ShouldAllBe(t => t.State == SyncSongState.AlreadyThere);
        (b1.SongsReceived + b2.SongsReceived).ShouldBe(1);
    }

    [Theory]
    [InlineData("https://name.trycloudflare.com/#abc", "https://name.trycloudflare.com", "abc")]
    [InlineData("  https://name.ngrok.app#abc \n", "https://name.ngrok.app", "abc")]
    [InlineData("https://name.trycloudflare.com/", null, null)]
    [InlineData("file:///c:/x#abc", null, null)]
    [InlineData("hello", null, null)]
    [InlineData("", null, null)]
    public void InvitesAreParsed(string text, string? address, string? key)
    {
        var invite = SyncInvite.Parse(text);
        invite.ShouldBe(address == null ? null : new SyncInvite(address, key!));
        if (invite != null)
            SyncInvite.Parse(invite.ToString()).ShouldBe(invite);
    }

    private static Task<SyncMessage> Next(Remote remote, Func<SyncMessage, bool> isExpected) => Next(remote.Inbox, isExpected);

    private static async Task<SyncMessage> Next(ConcurrentQueue<SyncMessage> queue, Func<SyncMessage, bool> isExpected)
    {
        SyncMessage? found = null;
        await Until(() =>
        {
            while (queue.TryDequeue(out var message))
            {
                if (!isExpected(message))
                    continue;
                found = message;
                return true;
            }

            return false;
        });
        return found!;
    }

    private static async Task Until(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            watch.ElapsedMilliseconds.ShouldBeLessThan(10_000, "timed out");
            await Task.Delay(10);
        }
    }

    public void Dispose()
    {
        _host.Dispose();
        _server.Dispose();
        Directory.Delete(_root, recursive: true);
    }
}
