using System.Globalization;
using System.Runtime.InteropServices;
using Backdesk.Core;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace Backdesk.Windows;

/// <summary>
/// UI Automation (FlaUI UIA3) on a helper thread (not joined to the session desktop: UIA works across desktops, and its COM
/// windows must not pin the session desktop). Measured on the WinForms fixture: the tree,
/// Invoke, Toggle and Value all work on a hidden desktop. Invoke is synchronous in the target, so a button that opens a
/// modal dialog blocks the call; buttons with a window handle therefore keep the posted BM_CLICK route.
/// Elements whose main provider is the MSAA proxy are not driven (oleacc may simulate a real mouse click for some controls).
/// </summary>
internal static class UiaTree
{
    public const int MaxNodes = 1500;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    public static AccessTree Get(IntPtr top)
    {
        using var auto = Create();
        Native.GetWindowRect(top, out var tr);
        var root = auto.FromHandle(top);
        var walker = auto.TreeWalkerFactory.GetControlViewWalker();
        var nodes = new List<AccessNode>();
        Walk(walker, root, null, tr, nodes, 0);
        return new AccessTree("uia", nodes);
    }

    public static InputResult Invoke(IntPtr top, string nodeId)
    {
        using var auto = Create();
        var el = Resolve(auto, top, nodeId);
        RequireSafe(el);
        string what;
        var unverified = new List<string>();
        try
        {
            if (el.Patterns.Invoke.IsSupported)
            {
                what = "InvokePattern.Invoke";
                el.Patterns.Invoke.Pattern.Invoke();
            }
            else if (el.Patterns.Toggle.IsSupported)
            {
                what = "TogglePattern.Toggle";
                el.Patterns.Toggle.Pattern.Toggle();
            }
            else if (el.Patterns.SelectionItem.IsSupported)
            {
                what = "SelectionItemPattern.Select";
                el.Patterns.SelectionItem.Pattern.Select();
            }
            else
            {
                throw new BackdeskException(ErrorCodes.Unsupported, $"Control {nodeId} ({el.ControlType}) has no Invoke, Toggle or SelectionItem pattern.");
            }
        }
        catch (Exception e) when (e is TimeoutException or COMException)
        {
            what = "InvokePattern.Invoke";
            unverified.Add("completed: the provider did not return within 2 s (a modal dialog may have opened); the call was made");
        }

        return new InputResult("uia", Target(el, top), [what], null) { Unverified = unverified, Accessibility = "uia" };
    }

    /// <summary>ValuePattern.SetValue with read-back; null when the control has no usable ValuePattern.</summary>
    public static InputResult? SetText(IntPtr top, string nodeId, string text)
    {
        using var auto = Create();
        var el = Resolve(auto, top, nodeId);
        if (!el.Patterns.Value.IsSupported || el.Properties.IsPassword.ValueOrDefault || IsMsaaProxy(el)
            || el.Patterns.Value.Pattern.IsReadOnly.ValueOrDefault)
        {
            return null;
        }

        var value = el.Patterns.Value.Pattern;
        var before = value.Value.ValueOrDefault;
        value.SetValue(text);
        var after = value.Value.ValueOrDefault;
        return new InputResult("uia", Target(el, top), [$"ValuePattern.SetValue (text length {text.Length})"], null)
        {
            Unverified = after == text ? [] : ["text_readback: ValuePattern did not return the text that was set"],
            Accessibility = "uia",
            TextBefore = before,
            TextAfter = after,
        };
    }

    private static UIA3Automation Create() => new() { TransactionTimeout = Timeout, ConnectionTimeout = Timeout };

    private static void Walk(ITreeWalker walker, AutomationElement parent, string? parentId, Native.Rect tr, List<AccessNode> nodes, int depth)
    {
        if (depth > 40)
        {
            return;
        }

        for (var el = walker.GetFirstChild(parent); el is not null && nodes.Count < MaxNodes; el = walker.GetNextSibling(el))
        {
            var type = el.Properties.ControlType.ValueOrDefault;
            if (type == ControlType.TitleBar)
            {
                continue; // non-client caption buttons and system menu are not app controls
            }

            var hwnd = el.Properties.NativeWindowHandle.ValueOrDefault;
            var id = Id(el, hwnd);
            var r = el.Properties.BoundingRectangle.ValueOrDefault;
            nodes.Add(new AccessNode(id, parentId, type.ToString(), el.Properties.Name.ValueOrDefault ?? "",
                new PixelRect((int)r.X - tr.Left, (int)r.Y - tr.Top, (int)r.Width, (int)r.Height),
                el.Properties.IsEnabled.ValueOrDefault, !el.Properties.IsOffscreen.ValueOrDefault,
                hwnd == IntPtr.Zero ? 0 : Native.GetDlgCtrlID(hwnd), hwnd.ToInt64())
            {
                Value = el.Patterns.Value.IsSupported && !el.Properties.IsPassword.ValueOrDefault ? el.Patterns.Value.Pattern.Value.ValueOrDefault : null,
            });
            Walk(walker, el, id, tr, nodes, depth + 1);
        }
    }

    private static string Id(AutomationElement el, IntPtr hwnd) => hwnd != IntPtr.Zero
        ? "h" + hwnd.ToInt64().ToString(CultureInfo.InvariantCulture)
        : "u" + string.Join(".", (el.Properties.RuntimeId.ValueOrDefault ?? []).Select(i => i.ToString(CultureInfo.InvariantCulture)));

    private static AutomationElement Resolve(UIA3Automation auto, IntPtr top, string nodeId)
    {
        if (nodeId.StartsWith('h') && long.TryParse(nodeId.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var h))
        {
            if (!Native.IsWindow((IntPtr)h) || Native.GetAncestor((IntPtr)h, Native.GaRoot) != top)
            {
                throw new BackdeskException(ErrorCodes.TargetNotInSession, $"Control {nodeId} is not inside window {top}.");
            }

            return auto.FromHandle((IntPtr)h);
        }

        if (nodeId.StartsWith('u'))
        {
            var walker = auto.TreeWalkerFactory.GetControlViewWalker();
            var found = Find(walker, auto.FromHandle(top), nodeId, 0);
            return found ?? throw new BackdeskException(ErrorCodes.WindowGone, $"Control {nodeId} no longer exists in window {top}.");
        }

        throw new BackdeskException(ErrorCodes.InvalidArgument, $"Bad nodeId '{nodeId}'.");
    }

    private static AutomationElement? Find(ITreeWalker walker, AutomationElement parent, string nodeId, int depth)
    {
        for (var el = walker.GetFirstChild(parent); el is not null && depth < 40; el = walker.GetNextSibling(el))
        {
            if (Id(el, el.Properties.NativeWindowHandle.ValueOrDefault) == nodeId)
            {
                return el;
            }

            if (Find(walker, el, nodeId, depth + 1) is { } hit)
            {
                return hit;
            }
        }

        return null;
    }

    private static bool IsMsaaProxy(AutomationElement el)
    {
        var d = el.Properties.ProviderDescription.ValueOrDefault ?? "";
        var main = d.IndexOf("Main", StringComparison.Ordinal);
        return main >= 0 && d.IndexOf("MSAA Proxy", main, StringComparison.Ordinal) is var i && i >= 0
            && (d.IndexOf(';', main) is var semi && (semi < 0 || i < semi));
    }

    private static void RequireSafe(AutomationElement el)
    {
        if (IsMsaaProxy(el))
        {
            throw new BackdeskException(ErrorCodes.Unsupported,
                "This control is only reachable through the MSAA proxy, which can simulate a real mouse click; backdesk does not drive it.");
        }
    }

    private static TargetInfo Target(AutomationElement el, IntPtr top)
    {
        var hwnd = el.Properties.NativeWindowHandle.ValueOrDefault;
        return hwnd != IntPtr.Zero
            ? Windowing.Target(hwnd)
            : new TargetInfo(top.ToInt64(), el.Properties.ControlType.ValueOrDefault.ToString(), el.Properties.Name.ValueOrDefault ?? "", Id(el, hwnd));
    }
}
