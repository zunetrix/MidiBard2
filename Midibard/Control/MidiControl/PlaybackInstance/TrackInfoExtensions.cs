namespace MidiBard;

public static class TrackInfoExtensions
{
    public static bool IsEnabled(this TrackInfo t, TrackStatus[] trackStatus)
        => trackStatus[t.Index].Enabled;

    public static uint? InstrumentIdFromTrackName(this TrackInfo t, uint? defaultId = null, bool overrideToDefault = false)
        => overrideToDefault && defaultId.HasValue
            ? defaultId
            : TrackNameParser.GetInstrumentId(t.TrackName, defaultId);
}
