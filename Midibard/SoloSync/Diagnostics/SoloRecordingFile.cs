using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace MidiBard.SoloSync.Diagnostics;

/// <summary>Reads and writes a <see cref="SoloRecording"/> as a semicolon separated text file, one event per line.</summary>
internal static class SoloRecordingFile
{
    public const string Extension = ".solo.csv";
    private const string Version = "1";
    private const string Columns = "timeMs;kind;source;key;notes;tones;text;x;y;z";

    /// <summary>Tells the recordings of one machine (same clock) from those of another, without storing its name.</summary>
    public static string MachineId { get; } =
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.MachineName)))[..8];

    public static void Write(TextWriter writer, SoloRecording recording)
    {
        writer.WriteLine($"# version={Version}");
        writer.WriteLine($"# machine={recording.Machine}");
        writer.WriteLine($"# entity={recording.EntityId:X}");
        writer.WriteLine($"# name={Clean(recording.Name)}");
        writer.WriteLine(Columns);

        foreach (var e in recording.Events)
        {
            writer.WriteLine(string.Join(';',
                e.TimeMs.ToString("0.000", CultureInfo.InvariantCulture),
                e.Kind,
                e.Source.ToString("X"),
                e.Key.ToString(CultureInfo.InvariantCulture),
                Convert.ToHexString(e.Notes),
                Convert.ToHexString(e.Tones),
                Clean(e.Text),
                e.X.ToString("0.###", CultureInfo.InvariantCulture),
                e.Y.ToString("0.###", CultureInfo.InvariantCulture),
                e.Z.ToString("0.###", CultureInfo.InvariantCulture)));
        }
    }

    public static SoloRecording Read(TextReader reader)
    {
        var header = new Dictionary<string, string>();
        var events = new List<SoloEvent>();

        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line == Columns)
                continue;

            if (line.StartsWith("# "))
            {
                var separator = line.IndexOf('=');
                if (separator > 0)
                    header[line[2..separator]] = line[(separator + 1)..];
                continue;
            }

            events.Add(ParseEvent(line));
        }

        if (header.GetValueOrDefault("version") != Version)
            throw new InvalidDataException("Not a solo recording, or made by another version.");

        return new SoloRecording(
            header.GetValueOrDefault("machine", ""),
            uint.Parse(header.GetValueOrDefault("entity", "0"), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            header.GetValueOrDefault("name", ""),
            events);
    }

    private static SoloEvent ParseEvent(string line)
    {
        var f = line.Split(';');
        if (f.Length != 10)
            throw new InvalidDataException($"Bad line: {line}");

        return new SoloEvent(double.Parse(f[0], CultureInfo.InvariantCulture), Enum.Parse<SoloEventKind>(f[1]))
        {
            Source = uint.Parse(f[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            Key = int.Parse(f[3], CultureInfo.InvariantCulture),
            Notes = Convert.FromHexString(f[4]),
            Tones = Convert.FromHexString(f[5]),
            Text = f[6],
            X = float.Parse(f[7], CultureInfo.InvariantCulture),
            Y = float.Parse(f[8], CultureInfo.InvariantCulture),
            Z = float.Parse(f[9], CultureInfo.InvariantCulture),
        };
    }

    private static string Clean(string text) => text.Replace(';', ',').ReplaceLineEndings(" ");
}
