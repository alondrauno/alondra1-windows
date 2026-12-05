using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace HeyGenda.App.Shell;

/// <summary>
/// UI quality gate (AL1-SPEC-0014 §11.5), run with <c>--snapshot</c>: every visible control a person can use, fully in
/// view, has a name UI Automation (and so a screen reader) reads — not empty and not a .NET type name, which is what an
/// unnamed data item reads as — and a target of at least 24×24 (WCAG 2.5.8); nothing is cut off at the window's side.
/// Written next to the snapshot as <c>&lt;name&gt;.a11y.txt</c>: the first line counts what was checked, every further
/// line is a problem.
/// </summary>
public static class AccessibilityCheck
{
    public static IReadOnlyList<string> Run(Window window)
    {
        var problems = new List<string>();
        if (window.Content is not FrameworkElement root)
            return ["checked 0 controls"];
        var bounds = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
        var count = 0;
        foreach (var element in Descendants(root).OfType<Control>())
        {
            if (!element.IsVisible || !element.IsEnabled || !IsInteractive(element))
                continue;
            Rect box;
            try { box = element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize)); }
            catch (InvalidOperationException) { continue; }
            if (box.Width < 1 || box.Height < 1)
                continue;
            if (box.Right > bounds.Right + 1 && !InsideScroller(element, root))
                problems.Add($"cut at the window's side: {Describe(element, box)}");
            // Only what is fully in view: a control scrolled partly out of sight is checked where it is fully visible.
            if (!Contains(bounds, box) || !Contains(Viewport(element, root), box))
                continue;
            count++;
            var name = NameOf(element);
            if (string.IsNullOrWhiteSpace(name))
                problems.Add($"no accessible name: {Describe(element, box)}");
            else if (LooksLikeTypeName(name))
                problems.Add($"accessible name is a type name \"{name}\": {Describe(element, box)}");
            if (element is not TextBoxBase && (box.Width < 24 - 0.5 || box.Height < 24 - 0.5))
                problems.Add($"target smaller than 24×24 ({box.Width:0}×{box.Height:0}): {Describe(element, box)}");
        }
        return [$"checked {count} controls", .. problems.Distinct()];
    }

    private static bool IsInteractive(Control element) =>
        element is ButtonBase or TextBoxBase or ComboBox or Slider or PasswordBox or ListBoxItem or TabItem or TreeViewItem
        && element.Focusable;

    private static string NameOf(UIElement element)
    {
        try { return UIElementAutomationPeer.CreatePeerForElement(element)?.GetName() ?? ""; }
        catch (InvalidOperationException) { return ""; }
    }

    private static bool LooksLikeTypeName(string name) =>
        !name.Contains(' ') && name.Contains('.') && (name.StartsWith("Hey Genda.", StringComparison.Ordinal) || name.StartsWith("System.", StringComparison.Ordinal));

    private static bool Contains(Rect outer, Rect inner) =>
        inner.Left >= outer.Left - 0.5 && inner.Top >= outer.Top - 0.5 && inner.Right <= outer.Right + 0.5 && inner.Bottom <= outer.Bottom + 0.5;

    /// <summary>The visible area of the nearest scrolling ancestor, in root coordinates (the whole root without one).</summary>
    private static Rect Viewport(DependencyObject element, FrameworkElement root)
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null && parent != root; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is ScrollContentPresenter presenter)
            {
                try { return presenter.TransformToAncestor(root).TransformBounds(new Rect(presenter.RenderSize)); }
                catch (InvalidOperationException) { break; }
            }
        }
        return new Rect(0, 0, root.ActualWidth, root.ActualHeight);
    }

    private static bool InsideScroller(DependencyObject element, FrameworkElement root)
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null && parent != root; parent = VisualTreeHelper.GetParent(parent))
            if (parent is ScrollViewer { HorizontalScrollBarVisibility: not ScrollBarVisibility.Disabled })
                return true;
        return false;
    }

    private static string Describe(Control element, Rect box)
    {
        var id = string.IsNullOrEmpty(element.Name) ? "" : "#" + element.Name + " ";
        var name = NameOf(element);
        return $"{element.GetType().Name} {id}\"{(name.Length > 40 ? name[..40] : name)}\" at {box.Left:0},{box.Top:0} {box.Width:0}×{box.Height:0}";
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            var children = VisualTreeHelper.GetChildrenCount(node);
            for (var i = children - 1; i >= 0; i--)
                stack.Push(VisualTreeHelper.GetChild(node, i));
        }
    }
}
