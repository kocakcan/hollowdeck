using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Hollowdeck.UI;

// The stacked explanation panel that appears beside whatever the player is
// pointing at - a card's keywords, an enemy's telegraphed move. One widget so
// there is one answer to "what does a tooltip look like in this game", which
// there was not: this started as private methods inside CardView, so only the
// combat hand had it, and the enemy intent had to make do with a stock Godot
// TooltipText reading "Inflicts Weak".
//
// Deliberately not Godot's built-in tooltip system (TooltipText,
// _make_custom_tooltip, [hint=] spans). That only ever fires from real OS
// mouse motion, and both surfaces this serves are fully keyboard-driven -
// arrow-key card selection and arrow-key enemy target-locking have no mouse
// motion to fire it. Callers drive Show/Hide from whichever input path
// happened, and the two behave identically because they run the same code.
// The root is an HBoxContainer of stacked columns rather than one column,
// which matters only in the case that made it necessary: a combatant carrying
// eight statuses. The panel grows one box per thing it explains and had no
// bound at all, so a tall stack was clamped as high as the viewport allows and
// then simply ran off the bottom - a readout whose last entries cannot be read.
// Wrapping into a second column is the whole fix, and it is measured rather than
// estimated: box heights are only known after a layout pass, so Balance runs
// from _Process on the first frame they are real.
public partial class HoverTooltip : HBoxContainer
{
    // Above PileViewPopup's own ZIndex of 2000. The popup is the deepest
    // overlay in the game and its cards are focusable, so a tooltip that
    // merely beat the screen (the old value was 500) rendered *behind* the
    // very popup that spawned it.
    private const int OverlayZIndex = 2500;

    private const float BoxWidth = 200f;

    // The gap between stacked boxes, held as a constant because Balance has to
    // count it as well as apply it: a column of seven boxes carries six of these
    // and a budget that ignored them overshot the canvas by exactly that much.
    private const int BoxSeparation = 4;
    private const float AnchorGap = 8f;
    private const float ViewportMargin = 8f;

    // Where the panel sits relative to what it explains. Three hosts, three
    // answers: a card is a small box in a row of them with clear air above it,
    // an enemy is a 220x300 view whose top edge is already near the top of the
    // screen, and the player's status row is in the top-left corner underneath
    // the run's own chrome.
    public enum Placement
    {
        // Above the anchor, flipping below when there is no room. Cards.
        AboveAnchor,

        // Beside the anchor, on whichever side faces *away* from the middle of
        // the screen, top-aligned with it. Enemies: above is off-screen for
        // them, and the flip-below that produced put the panel squarely over
        // the fanned hand - the one region of a combat screen a panel must
        // never cover, since it is what the player is reading it in order to
        // decide about. Facing outward is what keeps a left-hand enemy's panel
        // off the enemy standing next to it.
        BesideAnchor,

        // Below the anchor, always - no flip. The player's status row, which is
        // the bottom entry of the top-left column, and the one anchor in the
        // game both other answers get wrong. AboveAnchor *finds* room up there
        // and spends it painting over the gold chip and the relic grid, which
        // are exactly what a player reading their own statuses may also be
        // reading; BesideAnchor aims outward from the middle of the screen,
        // which from the left column means off the edge, so ClampX drags it
        // straight back over the row. Below is empty backdrop down to the hand.
        BelowAnchor,
    }

    private Control? _anchor;
    private Placement _placement;

    // The boxes in roster order, kept because the columns they live in are a
    // layout answer that gets recomputed and the order is not.
    private readonly List<Control> _boxes = new();

    // Parented to the current scene rather than to the anchor: the anchor is
    // often inside a ScrollContainer (the card picker, the deck popup) or a
    // clipping panel, and a child would be clipped by it. No screen in the
    // game uses a CanvasLayer, so the scene root is the topmost Control
    // everywhere and one parenting rule covers every caller.
    public static HoverTooltip? Show(
        Control anchor, IEnumerable<Keywords.Entry> boxes, Placement placement = Placement.AboveAnchor)
    {
        var entries = boxes.ToList();
        if (entries.Count == 0) return null;

        var tooltip = new HoverTooltip
        {
            MouseFilter = MouseFilterEnum.Ignore,
            ZIndex = OverlayZIndex,
            _anchor = anchor,
            _placement = placement,
        };
        tooltip.AddThemeConstantOverride("separation", BoxSeparation);
        var column = tooltip.NewColumn();
        foreach (var entry in entries)
        {
            var box = BuildBox(entry);
            tooltip._boxes.Add(box);
            column.AddChild(box);
        }

        anchor.GetTree().CurrentScene.AddChild(tooltip);

        // Rough placement now, because the container's real Size isn't known
        // until its own layout pass runs; _Process corrects it from the next
        // frame on, once Size reflects the actual content. Rough in the same
        // *direction* the corrected position will be, so the first frame isn't
        // a visible jump across the screen.
        tooltip.GlobalPosition = placement switch
        {
            Placement.BesideAnchor => anchor.GlobalPosition + new Vector2(anchor.Size.X + AnchorGap, 0),
            Placement.BelowAnchor => anchor.GlobalPosition + new Vector2(0, anchor.Size.Y + AnchorGap),
            _ => anchor.GlobalPosition + new Vector2(0, -40 * entries.Count - AnchorGap),
        };
        return tooltip;
    }

    // Not named Hide: Control already has one, and it means "set Visible =
    // false". A tooltip is never hidden-but-alive - it is built on show and
    // freed on dismiss, so the caller's null field is the only "no tooltip"
    // state there is.
    public void Dismiss()
    {
        _anchor = null;
        QueueFree();
    }

    // Tracked every frame rather than positioned once. Three of the four hosts
    // move after the tooltip is up: RewardScreen tweens an endless idle sway on
    // its cards, the card picker scrolls under keyboard focus, and the combat
    // hand re-fans as cards are played. A one-shot CallDeferred placement (what
    // this used to be) left the panel behind in all three.
    public override void _Process(double delta)
    {
        if (_anchor is null || !IsInstanceValid(_anchor) || !_anchor.IsInsideTree())
        {
            Dismiss();
            return;
        }

        Balance();
        GlobalPosition = Clamp(_anchor.GetGlobalRect());
    }

    /// How many things this panel explains, across however many columns it took.
    /// The columns are a layout answer; the box count is the readout.
    public int BoxCount => _boxes.Count;

    // Wrap the stack into as many columns as the viewport's height needs, once
    // the boxes have real heights. Greedy within a column and in roster order,
    // so a box never moves past one that was authored before it - the panel
    // reads top to bottom then left to right, which is the order Keywords.All
    // hands them over in.
    //
    // Recomputed every frame rather than latched after the first pass, and that
    // is not defensiveness. A box's height is a wrapped Label's height, which is
    // not final on the frame the box is created: measured, an early single pass
    // split fifteen boxes off heights around 40px and produced columns that were
    // really 1229px tall - a wrap that ran, latched, and fixed nothing. Applying
    // only an assignment that differs is what keeps re-running it free.
    private void Balance()
    {
        if (_boxes.Count == 0 || _boxes.Any(box => box.Size.Y <= 0f)) return;

        float budget = GetViewportRect().Size.Y - (ViewportMargin * 2f);
        var wanted = Assign(ShortestLimitFor(budget));
        if (AlreadyLaidOut(wanted)) return;

        while (GetChildCount() <= wanted[^1]) NewColumn();
        for (int i = 0; i < _boxes.Count; i++)
        {
            var target = GetChild<VBoxContainer>(wanted[i]);
            if (_boxes[i].GetParent() == target) continue;
            _boxes[i].GetParent().RemoveChild(_boxes[i]);
            target.AddChild(_boxes[i]);
        }

        // Trailing columns a narrower split emptied out. An empty VBoxContainer
        // still takes the HBox's separation, so leaving them shifts the panel.
        for (int i = GetChildCount() - 1; i > wanted[^1]; i--)
        {
            var stale = GetChild(i);
            RemoveChild(stale);
            stale.QueueFree();
        }

        // Control.Size clamps *up* to the minimum and never back down, so a
        // panel that split fifteen boxes into two columns kept the height it had
        // while they were one - which is not cosmetic here, because Clamp
        // positions off Size and would go on holding the panel against a bottom
        // edge it no longer reaches. Measured: without this the wrap runs, the
        // columns are right, and the panel still reports 1229px.
        ResetSize();
    }

    // The shortest column height that still fits the stack into the *fewest*
    // columns the budget allows. Filling each column to the budget before
    // opening the next is the obvious rule and the wrong one: it makes every
    // panel that wraps at all a full-canvas-height panel, which is not merely
    // ugly - ClampY then has nowhere to put it but the top of the screen, and
    // the anchor stops participating in its own placement. Measured on the
    // nine-status case: the greedy fill put seven boxes in the first column,
    // pinned the panel to y=8 and painted BelowAnchor straight over the relic
    // grid, the status row it was explaining and the potion belt - i.e. it did
    // the exact thing this placement was added to avoid.
    //
    // Bisection rather than total/columns, because boxes are different heights
    // and an average is not a feasible limit. Twenty steps over a range of a few
    // hundred pixels lands well inside a pixel.
    private float ShortestLimitFor(float budget)
    {
        int columns = Assign(budget)[^1] + 1;
        float low = _boxes.Max(box => box.Size.Y);
        float high = budget;
        for (int step = 0; step < 20 && high - low > 0.5f; step++)
        {
            float mid = (low + high) / 2f;
            if (Assign(mid)[^1] + 1 <= columns) high = mid;
            else low = mid;
        }

        return high;
    }

    // Which column each box lands in, filling to `limit` before opening the
    // next. Pure, so ShortestLimitFor can probe it without touching the tree.
    private List<int> Assign(float limit)
    {
        var wanted = new List<int>(_boxes.Count);
        int column = 0;
        float used = 0f;
        foreach (var box in _boxes)
        {
            float gap = used > 0f ? BoxSeparation : 0f;
            // Never break onto an empty column: a single box taller than the
            // whole limit still has to go somewhere, and starting a fresh one
            // for it would leave an empty column behind every time.
            if (used > 0f && used + gap + box.Size.Y > limit)
            {
                column++;
                used = 0f;
                gap = 0f;
            }

            wanted.Add(column);
            used += gap + box.Size.Y;
        }

        return wanted;
    }

    private bool AlreadyLaidOut(List<int> wanted)
    {
        for (int i = 0; i < _boxes.Count; i++)
        {
            if (wanted[i] >= GetChildCount()) return false;
            if (_boxes[i].GetParent() != GetChild(wanted[i])) return false;
        }

        return GetChildCount() == wanted[^1] + 1;
    }

    private VBoxContainer NewColumn()
    {
        var column = new VBoxContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsVertical = SizeFlags.ShrinkBegin,
        };
        column.AddThemeConstantOverride("separation", BoxSeparation);
        AddChild(column);
        return column;
    }

    // Above the anchor by default - that is where the reference layout puts it
    // and it keeps the panel clear of the hand. A card in the top row of a
    // picker grid has no room up there, so flip below rather than letting the
    // panel run off the top of the screen; horizontally, slide back inside.
    private Vector2 Clamp(Rect2 anchorRect)
    {
        var screen = GetViewportRect().Size;
        return _placement switch
        {
            Placement.BesideAnchor =>
                new Vector2(ClampX(BesideX(anchorRect, screen), screen), ClampY(BesideY(anchorRect), screen)),
            Placement.BelowAnchor =>
                new Vector2(ClampX(anchorRect.Position.X, screen), ClampY(anchorRect.End.Y + AnchorGap, screen)),
            _ => new Vector2(ClampX(anchorRect.Position.X, screen), ClampY(AboveOrBelowY(anchorRect), screen)),
        };
    }

    private float AboveOrBelowY(Rect2 anchorRect)
    {
        float above = anchorRect.Position.Y - Size.Y - AnchorGap;
        return above >= ViewportMargin ? above : anchorRect.End.Y + AnchorGap;
    }

    // Outward from the middle of the screen, so the panel lands in the margin
    // rather than on the enemy next door. The clamp below can still pull it
    // back over the anchor in the worst case (four enemies, so the outermost is
    // already close to the edge) - overlapping the creature the panel is
    // *about* is the acceptable failure; overlapping the hand is not.
    // Bottom-aligned to the anchor rather than top-aligned. Both keep the panel
    // level with the enemy and off the hand; this one also keeps it out of the
    // top corners, where combat's own chrome lives - the pile counter bar on
    // the right, the gold/relic column on the left. An enemy view is 300px tall
    // against a ~135px panel, so the difference is the whole HUD band.
    private float BesideY(Rect2 anchorRect) => anchorRect.End.Y - Size.Y;

    private float BesideX(Rect2 anchorRect, Vector2 screen) =>
        anchorRect.GetCenter().X < screen.X / 2f
            ? anchorRect.Position.X - Size.X - AnchorGap
            : anchorRect.End.X + AnchorGap;

    private float ClampX(float x, Vector2 screen) =>
        Mathf.Clamp(x, ViewportMargin, Mathf.Max(ViewportMargin, screen.X - Size.X - ViewportMargin));

    private float ClampY(float y, Vector2 screen) =>
        Mathf.Clamp(y, ViewportMargin, Mathf.Max(ViewportMargin, screen.Y - Size.Y - ViewportMargin));

    // One small dark bronze-bordered box per keyword: a coloured title line
    // matching that keyword's inline highlight colour in the card text, plus
    // its explanation below. Stacked by Show when there is more than one.
    private static Control BuildBox(Keywords.Entry entry)
    {
        var panel = new PanelContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
            SizeFlagsVertical = SizeFlags.ShrinkBegin,
        };
        panel.AddThemeStyleboxOverride("panel", ChromeStyles.PanelStyle());

        var vbox = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        vbox.AddThemeConstantOverride("separation", 2);
        panel.AddChild(vbox);

        var title = new Label
        {
            Text = entry.Keyword,
            CustomMinimumSize = new Vector2(BoxWidth, 0),
            MouseFilter = MouseFilterEnum.Ignore,
        };
        title.AddThemeColorOverride("font_color", entry.Color);
        title.AddThemeFontSizeOverride("font_size", 16);
        vbox.AddChild(title);

        var body = new Label
        {
            Text = entry.Blurb,
            CustomMinimumSize = new Vector2(BoxWidth, 0),
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        body.AddThemeFontSizeOverride("font_size", 16);
        body.AddThemeColorOverride("font_color", new Color(0.85f, 0.85f, 0.85f));
        vbox.AddChild(body);

        return panel;
    }
}
