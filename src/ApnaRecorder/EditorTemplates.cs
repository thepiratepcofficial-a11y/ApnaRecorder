using System.Collections.Immutable;

namespace ApnaRecorder;

/// <summary>Ready-made things for the library: stickers, texts, and templates of several parts that form a group.</summary>
public static class EditorTemplates
{
    public static readonly Overlay PlainText = new() { Kind = OverlayKind.Text, Width = 0.9, FadeIn = 0.3, FadeOut = 0.3 };

    public static IEnumerable<(string Name, string Tip, Overlay Item)> Texts()
    {
        var text = PlainText;
        yield return ("Title", "Big title in the middle", text with { Text = "Your title", Size = 0.13, Outline = true });
        yield return ("Caption", "Line at the bottom, like subtitles", text with { Text = "Your caption", Size = 0.06, Y = 0.88, Outline = true, FadeIn = 0, FadeOut = 0 });
        yield return ("Label", "Black writing in a yellow box", text with { Text = "Click here", Size = 0.06, Colour = Color.Black, Box = Color.FromArgb(230, 255, 205, 50), Width = 0.6 });
        yield return ("Name", "Name and job, slides in from the left", text with { Text = "Your name\nWhat you do", Size = 0.05, X = 0.2, Y = 0.8, Width = 0.5, Align = StringAlignment.Near, Box = Color.FromArgb(200, 20, 90, 170), Motion = TextMotion.SlideIn, FadeIn = 0 });
        yield return ("Plain text", "Simple writing without decoration", text with { Text = "Your text", Size = 0.07, Bold = false });
        yield return ("Credits", "Lines that move from the bottom to the top", text with { Text = "Thank you for watching\n\nMade with\nApnaRecorder", Size = 0.07, Motion = TextMotion.Credits, Length = 8, FadeIn = 0, FadeOut = 0 });
    }

    public static Overlay Sticker(ShapeKind shape)
    {
        var item = new Overlay { Kind = OverlayKind.Shape, Shape = shape, Width = 0.12, Colour = Color.FromArgb(230, 40, 40) };
        return shape switch
        {
            ShapeKind.Arrow => item with { Width = 0.16 },
            ShapeKind.Box => item with { Width = 0.3, Height = 0.25 },
            ShapeKind.Highlight => item with { Width = 0.3, Height = 0.1, Colour = Color.Gold },
            ShapeKind.Bar => item with { Width = 0.4, Height = 0.12, Colour = Color.FromArgb(20, 90, 170) },
            ShapeKind.Line => item with { Width = 0.3, Height = 0.015 },
            ShapeKind.Check => item with { Colour = Color.LimeGreen },
            ShapeKind.Star or ShapeKind.Bell or ShapeKind.Warning => item with { Colour = Color.Gold },
            ShapeKind.Bubble => item with { Width = 0.2, Colour = Color.White },
            ShapeKind.Pointer => item with { Width = 0.06, Colour = Color.White },
            ShapeKind.Question => item with { Width = 0.09, Colour = Color.FromArgb(40, 130, 220) },
            _ => item
        };
    }

    public static string NameOf(ShapeKind shape) => shape switch
    {
        ShapeKind.Box => "Frame", ShapeKind.Highlight => "Marker", ShapeKind.Check => "Right", ShapeKind.Cross => "Wrong", ShapeKind.Bubble => "Speech",
        ShapeKind.Pointer => "Mouse", _ => shape.ToString()
    };

    public static readonly Overlay BlurredArea = new() { Kind = OverlayKind.Blur, Width = 0.25, Height = 0.15, Length = 5 };

    /// <param name="Build">Makes the parts for this moment. The first part is the one to select.</param>
    /// <param name="Free">Can be dropped anywhere in the picture.</param>
    /// <param name="Shape">Also changes the shape of the video.</param>
    public sealed record Template(string Name, string Tip, Func<double, double, IEnumerable<Overlay>> Build, CanvasShape? Shape = null, bool NeedsVideo = false, bool Free = false);

    private static readonly Color Blue = Color.FromArgb(20, 90, 170), Red = Color.FromArgb(215, 30, 30);

    /// <summary>Build gets the time of the red line and the length of the video.</summary>
    public static readonly Template[] All =
    {
        new("Intro title", "Title with a line under it, in the first 4 seconds", (_, _) => new[]
        {
            PlainText with { Text = "Your title", Size = 0.13, Y = 0.44, Start = 0, Length = 4, Outline = true },
            PlainText with { Text = "What this video shows", Size = 0.055, Y = 0.63, Start = 0.4, Length = 3.6, Bold = false, Outline = true },
            Sticker(ShapeKind.Line) with { Width = 0.4, Height = 0.012, Y = 0.55, Start = 0.2, Length = 3.8, FadeIn = 0.3, FadeOut = 0.3, Colour = Color.Gold }
        }),
        new("Name below", "Name and job at the bottom left, for 5 seconds from the red line", (t, _) => new[]
        {
            PlainText with { Text = "Your name", Size = 0.06, X = 0.2, Y = 0.79, Width = 0.5, Align = StringAlignment.Near, Box = Color.FromArgb(235, Blue), Motion = TextMotion.SlideIn, FadeIn = 0, Start = t, Length = 5 },
            PlainText with { Text = "What you do", Size = 0.04, X = 0.2, Y = 0.88, Width = 0.5, Align = StringAlignment.Near, Bold = false, Colour = Color.Black, Box = Color.FromArgb(235, Color.White), Motion = TextMotion.SlideIn, FadeIn = 0, Start = t + 0.2, Length = 4.8 }
        }, Free: true),
        new("Subscribe", "Thank you, subscribe and bell, in the last 5 seconds", (_, end) => new[]
        {
            PlainText with { Text = "SUBSCRIBE", Size = 0.075, X = 0.47, Y = 0.62, Width = 0.6, Box = Red, Start = end - 4.5, Length = 4.5 },
            PlainText with { Text = "Thanks for watching", Size = 0.1, Y = 0.40, Outline = true, Start = end - 5, Length = 5 },
            Sticker(ShapeKind.Bell) with { Width = 0.055, X = 0.68, Y = 0.62, Start = end - 4, Length = 4, FadeIn = 0.3, FadeOut = 0.3 }
        }),
        new("Pointer", "Arrow with a label, to show where to click", (t, _) => new[]
        {
            PlainText with { Text = "Click here", Size = 0.055, X = 0.33, Y = 0.5, Width = 0.4, Colour = Color.Black, Box = Color.FromArgb(240, 255, 205, 50), Start = t, Length = 4 },
            Sticker(ShapeKind.Arrow) with { Width = 0.12, X = 0.52, Y = 0.5, Start = t, Length = 4, FadeIn = 0.3, FadeOut = 0.3 }
        }, Free: true),
        new("Step", "Number and what to do, for tutorials", (t, _) => new[]
        {
            PlainText with { Text = "Open the settings", Size = 0.05, X = 0.36, Y = 0.1, Width = 0.6, Align = StringAlignment.Near, Box = Color.FromArgb(215, 25, 25, 30), Start = t, Length = 5 },
            PlainText with { Text = "Step 1", Size = 0.05, X = 0.09, Y = 0.1, Width = 0.3, Box = Color.FromArgb(240, Color.SeaGreen), Start = t, Length = 5 }
        }, Free: true),
        new("Reels 9:16", "Upright video with blurred background, title on top and caption below", (_, end) => new[]
        {
            PlainText with { Text = "Your title", Size = 0.1, Y = 0.14, Outline = true, Start = 0, Length = end, FadeIn = 0, FadeOut = 0 },
            PlainText with { Text = "Follow for more", Size = 0.06, Y = 0.84, Box = Red, Start = 0, Length = end, FadeIn = 0, FadeOut = 0 }
        }, CanvasShape.Tall9x16),
        new("Two videos", "Second video small in the corner, with a name under it", (t, _) => new[]
        {
            new Overlay { Kind = OverlayKind.Video, Width = 0.3, X = 0.82, Y = 0.72, Start = t },
            PlainText with { Text = "Name", Size = 0.04, X = 0.82, Y = 0.92, Width = 0.3, Box = Color.FromArgb(230, Blue), FadeIn = 0, FadeOut = 0, Start = t }
        }, NeedsVideo: true, Free: true)
    };

    /// <summary>Adds the parts as one group. Returns the new state and the part to select.</summary>
    public static (EditState State, Guid Main) Apply(Template template, EditState state, double time, MediaInfo? video = null, PointF? place = null)
    {
        double length = state.Length;
        var group = Guid.NewGuid();
        var parts = template.Build(Math.Min(time, Math.Max(0, length - 1)), length).Select(p =>
        {
            if (video != null) p = p with { Length = video.Duration, Media = p.Kind == OverlayKind.Video ? video : null };
            double start = Math.Clamp(p.Start, 0, Math.Max(0, length - 0.3));
            return p with { Id = Guid.NewGuid(), Group = group, Start = start, Length = Math.Max(0.2, Math.Min(p.Length, length - start)) };
        }).ToList();
        if (template.Free && place is { } p)
        {
            double dx = p.X - (parts.Min(o => o.X) + parts.Max(o => o.X)) / 2, dy = p.Y - (parts.Min(o => o.Y) + parts.Max(o => o.Y)) / 2;
            dx = Math.Clamp(dx, 0.05 - parts.Min(o => o.X), 0.95 - parts.Max(o => o.X));
            dy = Math.Clamp(dy, 0.05 - parts.Min(o => o.Y), 0.95 - parts.Max(o => o.Y));
            parts = parts.ConvertAll(o => o with { X = o.X + dx, Y = o.Y + dy });
        }
        state = state with { Overlays = state.Overlays.AddRange(parts) };
        if (template.Shape is { } shape) state = state with { Shape = shape, Fill = CanvasFill.Blur };
        return (state, parts[0].Id);
    }
}
