using System;
using System.Collections.Generic;

namespace Chitrio.Commerce.Core;

/// <summary>
/// The buyer's yes / no to a COD order that waits for confirmation. One rule for both ways an answer arrives:
/// the buyer's confirm page (link) and the WhatsApp reply ("1" / "2") that Chitrio passes on to POST /cod/answer.
/// Pure code, unit tested.
/// </summary>
public static class CodAnswer
{
    public const string Yes = "yes", No = "no";
    public const string ViaLink = "link", ViaWhatsApp = "WhatsApp reply";

    public enum Step
    {
        /// <summary>Not a yes / no at all.</summary>
        BadAnswer,
        /// <summary>The order does not wait for an answer any more: nothing changes, the caller reports the current state.</summary>
        NotWaiting,
        /// <summary>COD is only possible after the advance payment: a plain yes cannot confirm this order.</summary>
        AdvanceRequired,
        Confirm,
        Decline,
    }

    /// <summary>"yes" / "no" (any case, spaces around) or null. Nothing else counts as an answer.</summary>
    public static string Normalize(string raw)
    {
        var a = (raw ?? "").Trim().ToLowerInvariant();
        return a is Yes or No ? a : null;
    }

    /// <param name="state">Chitrio.Cod.State of the order.</param>
    /// <param name="orderCancelled">The order is already cancelled.</param>
    /// <param name="action">Chitrio.Cod.Action of the order (none | confirm | prepaid | advance), empty without the COD shield.</param>
    /// <param name="answer">The raw answer.</param>
    public static Step Decide(string state, bool orderCancelled, string action, string answer)
    {
        var a = Normalize(answer);
        if (a == null) return Step.BadAnswer;
        if (state != "awaiting" || orderCancelled) return Step.NotWaiting;
        if (a == Yes && action == CodRisk.ActAdvance) return Step.AdvanceRequired;
        return a == Yes ? Step.Confirm : Step.Decline;
    }

    /// <summary>The order note. <paramref name="askOwnerToCancel"/>: no COD shield, so the owner cancels by hand.</summary>
    public static string Note(bool yes, string via, bool askOwnerToCancel) =>
        yes ? $"COD order confirmed by the buyer ({via})."
            : $"Buyer said NO to this COD order ({via})." + (askOwnerToCancel ? " Please cancel it." : "");

    /// <summary>The state to report for an order that has no COD state (never asked): "none".</summary>
    public static string StateOrNone(string state) => string.IsNullOrEmpty(state) ? "none" : state;
}

/// <summary>
/// A small brake for the public answer endpoint: wrong order / wrong token tries are counted per caller and per order,
/// and too many in the window are refused. Right answers are never slowed down. In memory, per process.
/// </summary>
public sealed class FailBrake
{
    readonly int _max;
    readonly TimeSpan _window;
    readonly Dictionary<string, (int Count, DateTime Start)> _hits = new();
    readonly object _lock = new();

    public FailBrake(int max, TimeSpan window)
    {
        _max = max;
        _window = window;
    }

    /// <summary>True when this key has used up its wrong tries for the current window.</summary>
    public bool Blocked(string key, DateTime utcNow)
    {
        lock (_lock)
        {
            return _hits.TryGetValue(key ?? "", out var h) && utcNow - h.Start < _window && h.Count >= _max;
        }
    }

    public void Fail(string key, DateTime utcNow)
    {
        lock (_lock)
        {
            if (_hits.Count > 5000) _hits.Clear();
            key ??= "";
            _hits[key] = _hits.TryGetValue(key, out var h) && utcNow - h.Start < _window ? (h.Count + 1, h.Start) : (1, utcNow);
        }
    }
}
