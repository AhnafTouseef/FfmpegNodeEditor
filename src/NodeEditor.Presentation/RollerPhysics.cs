namespace NodeEditor.Presentation;

/// <summary>
/// The motion of one roller column (a belt that turns), with no screen in it so it can be tested: a position in items (1.0 = one value),
/// dragged by the pointer, thrown with the speed it had when let go, slowed by friction, and finally pulled onto the nearest value by a
/// critically damped spring so it stops exactly in line. Columns that wrap (minutes, seconds) turn round for ever; the others are held
/// between their ends, with a rubber-band give past them. Every column has its own <see cref="RollerPhysics"/>, so each has its own momentum.
/// </summary>
public sealed class RollerPhysics
{
    public RollerPhysics(int minimum, int maximum, bool wrap)
    {
        if (maximum < minimum) throw new ArgumentException("maximum is below minimum");
        Minimum = minimum; Maximum = maximum; Wrap = wrap;
        Position = minimum;
    }

    public int Minimum { get; }
    public int Maximum { get; }
    public bool Wrap { get; }
    public int Count => Maximum - Minimum + 1;

    /// <summary>Where the belt is, in items. Whole numbers are exactly in line; with <see cref="Wrap"/> it keeps counting past the ends.</summary>
    public double Position { get; private set; }
    /// <summary>Items per second.</summary>
    public double Velocity { get; private set; }

    /// <summary>How quickly a thrown roller slows down (per second): the speed is multiplied by e^(-Friction*t).</summary>
    public double Friction { get; set; } = 4.2;
    /// <summary>Below this speed (items per second) the roller stops coasting and is pulled into line.</summary>
    public double SnapSpeed { get; set; } = 3.5;
    public double MaxSpeed { get; set; } = 140;
    /// <summary>Stiffness of the spring that pulls it into line (critically damped, so it never swings back and forth).</summary>
    public double Stiffness { get; set; } = 190;

    public bool IsDragging { get; private set; }
    private bool _snapping; private double _snapTarget;

    private readonly Queue<(double Time, double Position)> _samples = new();
    private double _clock;

    /// <summary>True when it is exactly in line on a value and not moving.</summary>
    public bool IsSettled => !IsDragging && !_snapping && Math.Abs(Velocity) < 1e-9 && Math.Abs(Position - Math.Round(Position)) < 1e-9 && InBounds(Position);

    /// <summary>The value in line with the middle (the nearest one while it is still turning).</summary>
    public int Value => ValueAt(Position);

    public int ValueAt(double position)
    {
        var n = (int)Math.Round(position, MidpointRounding.AwayFromZero);
        if (Wrap) { var m = (n - Minimum) % Count; if (m < 0) m += Count; return Minimum + m; }
        return Math.Clamp(n, Minimum, Maximum);
    }

    private bool InBounds(double p) => Wrap || (p >= Minimum - 1e-9 && p <= Maximum + 1e-9);

    /// <summary>Puts the belt on a value at once (no motion).</summary>
    public void Set(int value)
    {
        value = Wrap ? Minimum + (((value - Minimum) % Count) + Count) % Count : Math.Clamp(value, Minimum, Maximum);
        Position = value; Velocity = 0; _snapping = false; IsDragging = false; _samples.Clear();
    }

    /// <summary>Turns the belt to a value the short way round, under the spring, so it spins into place by itself.</summary>
    public void GlideTo(int value)
    {
        if (IsDragging) return;
        var target = Wrap ? Math.Round(Position) + Shortest(value - ValueAt(Position)) : Math.Clamp(value, Minimum, Maximum);
        // A far target is reached by a short fast spin, not a thousand-value blur: start the last few values short of it.
        const double MaxGlide = 12;
        if (Math.Abs(target - Position) > MaxGlide) Position = target - Math.Sign(target - Position) * MaxGlide;
        _snapTarget = target; _snapping = true; Velocity = 0;
    }

    /// <summary>Turns the belt on by a number of values (a notch of the mouse wheel, an arrow key), from where it is heading.</summary>
    public void NudgeBy(int items)
    {
        if (IsDragging || items == 0) return;
        var from = _snapping ? _snapTarget : Math.Round(Position);
        var target = from + items;
        _snapTarget = Wrap ? target : Math.Clamp(target, Minimum, Maximum);
        _snapping = true; Velocity *= 0.3;
    }

    private int Shortest(int delta)
    {
        if (!Wrap) return delta;
        delta = ((delta % Count) + Count) % Count;
        return delta > Count / 2 ? delta - Count : delta;
    }

    // ------------------------------------------------------------------ the pointer

    public void BeginDrag()
    {
        IsDragging = true; _snapping = false; Velocity = 0; _samples.Clear();
        _samples.Enqueue((_clock, Position));
    }

    /// <summary>Moves the belt by the pointer's movement (in items; dragging up is a positive amount). Past an end it gives, but only part of the way.</summary>
    public void DragBy(double items, double dt)
    {
        if (!IsDragging) return;
        _clock += Math.Max(0, dt);
        if (Wrap) Position += items;
        else
        {
            // Rubber band: past an end the belt only follows a third of the pointer's movement.
            const double Give = 0.35;
            double Raw(double p) => p < Minimum ? Minimum - (Minimum - p) / Give : p > Maximum ? Maximum + (p - Maximum) / Give : p;
            double Real(double r) => r < Minimum ? Minimum - (Minimum - r) * Give : r > Maximum ? Maximum + (r - Maximum) * Give : r;
            Position = Real(Raw(Position) + items);
        }
        _samples.Enqueue((_clock, Position));
        while (_samples.Count > 1 && _clock - _samples.Peek().Time > 0.1) _samples.Dequeue();
    }

    /// <summary>Lets go. The speed the belt had a moment before is kept, so a flick carries on turning.</summary>
    public void Release()
    {
        if (!IsDragging) return;
        IsDragging = false;
        var first = _samples.Count > 0 ? _samples.Peek() : (_clock, Position);
        var span = _clock - first.Item1;
        // A pause before letting go means "put it down here", not "throw it".
        Velocity = span > 0.008 && _samples.Count > 1 ? Math.Clamp((Position - first.Item2) / span, -MaxSpeed, MaxSpeed) : 0;
        _samples.Clear();
        if (Math.Abs(Velocity) < SnapSpeed) StartSnap();
    }

    /// <summary>Gives the belt a push (items per second), as if it had been flicked.</summary>
    public void Throw(double velocity)
    {
        if (IsDragging) return;
        Velocity = Math.Clamp(velocity, -MaxSpeed, MaxSpeed); _snapping = false;
        if (Math.Abs(Velocity) < SnapSpeed) StartSnap();
    }

    private void StartSnap()
    {
        _snapping = true;
        var target = Math.Round(Position + Velocity * 0.09, MidpointRounding.AwayFromZero);
        _snapTarget = Wrap ? target : Math.Clamp(target, Minimum, Maximum);
    }

    // ------------------------------------------------------------------ time

    /// <summary>Moves the motion on by <paramref name="dt"/> seconds. Returns true while anything is still moving.</summary>
    public bool Step(double dt)
    {
        if (IsDragging) { _clock += dt; return true; }
        if (IsSettled) return false;
        dt = Math.Clamp(dt, 0, 0.25);
        while (dt > 0)
        {
            var h = Math.Min(dt, 1.0 / 240);
            dt -= h;
            Integrate(h);
        }
        if (_snapping && Math.Abs(Position - _snapTarget) < 0.0008 && Math.Abs(Velocity) < 0.02)
        {
            Position = _snapTarget; Velocity = 0; _snapping = false;
        }
        return !IsSettled;
    }

    private void Integrate(double h)
    {
        // Pushed past an end: the rubber band pulls back whatever it was doing.
        if (!Wrap && !_snapping && !InBounds(Position))
        {
            _snapping = true; _snapTarget = Position < Minimum ? Minimum : Maximum;
        }
        if (_snapping)
        {
            var c = 2 * Math.Sqrt(Stiffness);
            var a = Stiffness * (_snapTarget - Position) - c * Velocity;
            Velocity += a * h; Position += Velocity * h;
            return;
        }
        Velocity *= Math.Exp(-Friction * h);
        Position += Velocity * h;
        if (Math.Abs(Velocity) < SnapSpeed) StartSnap();
        else if (!Wrap && !InBounds(Position)) { _snapping = true; _snapTarget = Position < Minimum ? Minimum : Maximum; }
    }
}
