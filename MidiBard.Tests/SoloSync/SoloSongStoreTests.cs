using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using MidiBard.SoloSync.Link;

namespace MidiBard.Tests.SoloSync;

public sealed class SoloSongStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"midibard-solo-{Guid.NewGuid():N}");
    private readonly List<string> _library = [];
    private readonly SoloSongStore _store;
    private bool _readable = true;

    public SoloSongStoreTests()
    {
        _store = new SoloSongStore(() => Folder, () => _library, _ => _readable);
    }

    private string Folder => Path.Combine(_root, "received");

    [Fact]
    public void SavesASongAndFindsItByContent()
    {
        var song = Song("My Song.mid", 1, 2, 3);

        _store.Save(song).State.ShouldBe(SoloSongState.Saved);

        _store.Find(song.Hash, "another name.mid", 3).ShouldBe(Path.Combine(Folder, "My Song.mid"));
        _store.Save(song).State.ShouldBe(SoloSongState.AlreadyThere);
        Files().ShouldBe(["My Song.mid"]);
    }

    [Fact]
    public void AnotherSongWithTheSameNameNeverOverwrites()
    {
        _store.Save(Song("a.mid", 1));
        _store.Save(Song("a.mid", 2)).State.ShouldBe(SoloSongState.Saved);
        _store.Save(Song("a.mid", 3)).State.ShouldBe(SoloSongState.Saved);

        Files().ShouldBe(["a (2).mid", "a (3).mid", "a.mid"], ignoreOrder: true);
        File.ReadAllBytes(Path.Combine(Folder, "a.mid")).ShouldBe([1]);
    }

    [Theory]
    [InlineData(@"..\..\evil.mid", "evil.mid")]
    [InlineData("../../evil.midi", "evil.midi")]
    [InlineData(@"C:\Windows\evil.MID", "evil.mid")]
    [InlineData("a:b.mid", "a_b.mid")]
    [InlineData("con.mid", "_con.mid")]
    [InlineData("nul.x.mid", "_nul.x.mid")]
    [InlineData(".mid", "_.mid")]
    [InlineData("..mid", "_.mid")]
    public void NamesFromTheNetworkCanNotLeaveTheFolder(string sent, string expected)
    {
        SoloSongStore.CleanName(sent).ShouldBe(expected);
    }

    [Fact]
    public void LongNamesAreCut() => SoloSongStore.CleanName(new string('a', 500) + ".mid")!.Length.ShouldBeLessThan(130);

    [Theory]
    [InlineData("evil.exe")]
    [InlineData("evil.mid.exe")]
    [InlineData("evil")]
    [InlineData("")]
    public void OnlyMidiFilesAreSaved(string name)
    {
        _store.Save(Song(name, 1)).State.ShouldBe(SoloSongState.Failed);
        Files().ShouldBeEmpty();
    }

    [Fact]
    public void DamagedUnreadableAndHugeFilesAreRefused()
    {
        _store.Save(Song("a.mid", 1) with { Data = [2] }).State.ShouldBe(SoloSongState.Failed);
        _store.Save(Song("a.mid", new byte[SoloSongStore.MaxBytes + 1])).State.ShouldBe(SoloSongState.Failed);
        _store.Save(Song("a.mid")).State.ShouldBe(SoloSongState.Failed);
        _readable = false;
        _store.Save(Song("a.mid", 1)).State.ShouldBe(SoloSongState.Failed);

        Files().ShouldBeEmpty(); // no temporary file left either
    }

    [Fact]
    public void FindsASongOfTheLibraryOnlyWithTheSameContent()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "Song.mid");
        File.WriteAllBytes(path, [7, 8]);
        _library.Add(path);

        _store.Find(SoloSongStore.GetHash([7, 8]), "song.mid", 2).ShouldBe(path);
        _store.Find(SoloSongStore.GetHash([7, 9]), "song.mid", 2).ShouldBeNull();
    }

    private static SoloSongData Song(string name, params byte[] data) => new(SoloSongStore.GetHash(data), name, data);

    private List<string> Files() => Directory.Exists(Folder) ? Directory.GetFiles(Folder).Select(f => Path.GetFileName(f)!).ToList() : [];

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
