using System;
using System.Threading.Tasks;

namespace MidiBard;

/// <summary>
/// Runs a view's background reload (e.g. after a library change) on the framework thread, so the data
/// is swapped between frames while the old data stays on screen. Requests made while a reload runs
/// collapse into one more run after it, instead of overlapping reloads.
/// </summary>
public sealed class CoalescingReload
{
    private readonly Func<Task> _reload;
    private readonly string _name;
    private readonly object _sync = new();
    private bool _running;
    private bool _pending;

    public CoalescingReload(Func<Task> reload, string name)
    {
        _reload = reload;
        _name = name;
    }

    public void Request()
    {
        lock (_sync)
        {
            if (_running)
            {
                _pending = true;
                return;
            }
            _running = true;
        }

        _ = DalamudApi.Framework.Run(RunAsync);
    }

    private async Task RunAsync()
    {
        while (true)
        {
            try
            {
                await _reload();
            }
            catch (Exception ex)
            {
                DalamudApi.PluginLog.Error(ex, $"[{_name}] Background reload failed");
            }

            lock (_sync)
            {
                if (!_pending)
                {
                    _running = false;
                    return;
                }
                _pending = false;
            }
        }
    }
}
