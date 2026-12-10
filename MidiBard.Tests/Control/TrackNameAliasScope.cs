using MidiBard.Control;

namespace MidiBard.Tests.Control;

/// <summary>
/// Sets the track name aliases (the defaults, or the ones given) for one test and clears them after. The aliases are
/// static: a test class that uses this must be in the <see cref="TrackNameParserAliasTests"/> collection, which never
/// runs in parallel with other tests.
/// </summary>
public sealed class TrackNameAliasScope : IDisposable
{
    public TrackNameAliasScope(Dictionary<uint, List<string>>? aliases = null)
        => TrackNameParser.SetAliases(aliases ?? TrackNameParser.CreateDefaultAliases());

    public void Dispose() => TrackNameParser.SetAliases(null);
}
