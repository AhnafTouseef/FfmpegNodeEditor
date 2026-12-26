using NodeEditor.Core.Graph;
using NodeEditor.Presentation;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

public class NoodleShapeTests
{
    private static (double MinX, double MaxX) XRange(CurveSegment s)
    {
        double lo = double.MaxValue, hi = double.MinValue;
        for (var i = 0; i <= 200; i++) { var x = s.At(i / 200.0).X; lo = Math.Min(lo, x); hi = Math.Max(hi, x); }
        return (lo, hi);
    }

    [Theory]
    [InlineData(0, 100)] [InlineData(4, 150)] [InlineData(10, 300)] [InlineData(30, 0)] [InlineData(60, 20)] [InlineData(200, 20)] [InlineData(500, -300)]
    public void A_noodle_that_goes_forward_never_leaves_the_gap_between_its_two_sockets(double gap, double dy)
    {
        var segment = NodeLayout.Route(100, 50, Array.Empty<Waypoint>(), 100 + gap, 50 + dy).Single();
        var (lo, hi) = XRange(segment);
        Assert.True(lo >= 100 - 0.001 && hi <= 100 + gap + 0.001, $"gap {gap}: curve runs from x={lo:0.#} to {hi:0.#}, outside 100..{100 + gap}");
    }

    [Theory]
    [InlineData(-5, 0)] [InlineData(-20, 120)] [InlineData(-100, 10)] [InlineData(-600, 200)]
    public void A_noodle_to_a_socket_behind_turns_round_without_flying_off(double gap, double dy)
    {
        var segment = NodeLayout.Route(1000, 50, Array.Empty<Waypoint>(), 1000 + gap, 50 + dy).Single();
        var (lo, hi) = XRange(segment);
        Assert.True(hi - 1000 <= Math.Min(-gap * 0.75, 160) + 0.001, $"overshoots {hi - 1000:0.#} to the right");
        Assert.True(1000 + gap - lo <= 160 + 0.001, $"overshoots {1000 + gap - lo:0.#} to the left");
    }

    [Fact]
    public void The_handle_grows_smoothly_through_zero()
    {
        Assert.Equal(0, NodeLayout.HandleReach(0));
        Assert.True(Math.Abs(NodeLayout.HandleReach(0.5) - NodeLayout.HandleReach(-0.5)) < 1);
    }

    [Fact]
    public void A_reroute_point_acts_like_a_socket_so_lines_from_one_socket_share_the_curve_up_to_it_and_leave_it_separately()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(MediaInput, 0, 0);
        var b1 = c.Add(ClipTrim, 700, -200); var b2 = c.Add(ClipTrim, 700, 300);
        c.Wire(a.Out("clip"), b1.In("clip")); c.Wire(a.Out("clip"), b2.In("clip"));
        var x = a.Out("clip").X + 120;
        Assert.Equal(1, c.AddReroutesAlong(x, -3000, x, 3000));
        var lines = c.Connections.ToList();
        var s0 = lines[0].Segments; var s1 = lines[1].Segments;
        Assert.Equal(2, s0.Count); Assert.Equal(2, s1.Count);
        Assert.Equal(s0[0], s1[0]);                                          // one noodle up to the point
        Assert.NotEqual(s0[1], s1[1]);                                       // two noodles after it
        var point = lines[0].Waypoints[0];
        // the stretch before the point arrives like at an input, the stretch after it leaves like from an output
        Assert.True(s0[0].C2X <= point.X && s0[1].C1X >= point.X);
        Assert.Equal(s0[1].Y1, s0[1].C1Y); Assert.Equal(s0[0].Y2, s0[0].C2Y);   // horizontal at the point
        // a stretch only depends on its two ends: it equals a plain noodle between those ends
        var plain = NodeLayout.Route(s0[1].X1, s0[1].Y1, Array.Empty<Waypoint>(), s0[1].X2, s0[1].Y2).Single();
        Assert.Equal(plain, s0[1]);
    }
}
