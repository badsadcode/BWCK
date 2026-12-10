using System.Numerics;
using BWCK.Core.Geometry;
using BWCK.Core.Model;

namespace BWCK.Core.Physics;

/// <summary>Per-frame input for the preview controllers. Values in -1..1, mouse deltas in pixels.</summary>
public struct ControlInput
{
    public float Forward, Right, Up;
    public float MouseDX, MouseDY;
    public bool Jump, Sprint, Brake;
}

public enum PreviewMode { Walk, Fly, Drive }

/// <summary>Common camera output of every preview controller.</summary>
public interface IPreviewController
{
    Vector3 EyePosition { get; }
    float Yaw { get; }    // degrees, 0 = looking toward -Z
    float Pitch { get; }  // degrees, positive = up
    void Update(float dt, ControlInput input);
    string Hud { get; }
}

/// <summary>First-person walker: capsule made of stacked spheres, gravity, jumping, sliding along walls.</summary>
public sealed class WalkController : IPreviewController
{
    private readonly CollisionWorld _world;
    private Vector3 _feet;
    private Vector3 _velocity;
    private bool _grounded;

    public float Radius = 0.35f, Height = 1.8f, EyeHeight = 1.65f;
    public float WalkSpeed = 4.5f, SprintSpeed = 8f, JumpSpeed = 5.2f, Gravity = 18f, MouseSensitivity = 0.15f;

    public float Yaw { get; private set; }
    public float Pitch { get; private set; }
    public Vector3 EyePosition => _feet + new Vector3(0, EyeHeight, 0);
    public string Hud => $"WALK  {(_grounded ? "grounded" : "airborne")}  speed {new Vector2(_velocity.X, _velocity.Z).Length():0.0} m/s   [WASD] move  [Space] jump  [Shift] sprint  [Esc] exit";

    public WalkController(CollisionWorld world, Vector3 feet, float yaw)
    {
        _world = world; _feet = feet; Yaw = yaw;
    }

    public void Update(float dt, ControlInput input)
    {
        dt = MathF.Min(dt, 0.05f);
        Yaw -= input.MouseDX * MouseSensitivity;
        Pitch = Math.Clamp(Pitch - input.MouseDY * MouseSensitivity, -89f, 89f);

        var (fwd, right) = FlatAxes(Yaw);
        var wish = fwd * input.Forward + right * input.Right;
        if (wish.LengthSquared() > 1) wish = Vector3.Normalize(wish);
        float speed = input.Sprint ? SprintSpeed : WalkSpeed;
        float accel = _grounded ? 12f : 3f;
        var horiz = new Vector3(_velocity.X, 0, _velocity.Z);
        horiz = Vector3.Lerp(horiz, wish * speed, MathF.Min(1, accel * dt));
        _velocity = new Vector3(horiz.X, _velocity.Y, horiz.Z);

        if (_grounded && input.Jump) { _velocity.Y = JumpSpeed; _grounded = false; }
        _velocity.Y -= Gravity * dt;

        // Sub-step to avoid tunnelling through thin brushes.
        int steps = Math.Max(1, (int)MathF.Ceiling(_velocity.Length() * dt / (Radius * 0.5f)));
        float sdt = dt / steps;
        bool grounded = false;
        for (int s = 0; s < steps; s++)
        {
            _feet += _velocity * sdt;
            grounded |= Resolve();
        }
        _grounded = grounded;
        if (_world.TriangleCount > 0 && _feet.Y < _world.Bounds.Min.Y - 100) _feet.Y = _world.Bounds.Max.Y + 5; // fell out of the world
    }

    private bool Resolve()
    {
        bool grounded = false;
        // Three spheres: feet, middle, head.
        float[] offsets = { Radius, Height * 0.5f, Height - Radius };
        foreach (var off in offsets)
        {
            var c = _feet + new Vector3(0, off, 0);
            var resolved = _world.ResolveSphere(c, Radius, out var gn, out var hit);
            if (!hit) continue;
            var push = resolved - c;
            // Walkable slope: treat push as vertical-only so we don't slide down gentle ramps.
            if (off == offsets[0] && gn.Y > 0.7f)
            {
                grounded = true;
                // Convert the push into a vertical lift (lets the walker climb small steps), capped per resolve.
                push = new Vector3(0, MathF.Min(push.Length() / MathF.Max(gn.Y, 0.7f), 0.4f), 0);
                if (_velocity.Y < 0) _velocity.Y = 0;
            }
            else if (gn.Y < -0.5f && _velocity.Y > 0) _velocity.Y = 0; // bonked head
            _feet += push;
            // Remove velocity into the contact.
            if (push.LengthSquared() > 1e-10f)
            {
                var n = Vector3.Normalize(push);
                float into = Vector3.Dot(_velocity, n);
                if (into < 0) _velocity -= n * into;
            }
        }
        return grounded;
    }

    internal static (Vector3 Forward, Vector3 Right) FlatAxes(float yawDeg)
    {
        float y = yawDeg * MathUtil.Deg2Rad;
        var fwd = new Vector3(-MathF.Sin(y), 0, -MathF.Cos(y));
        var right = new Vector3(MathF.Cos(y), 0, -MathF.Sin(y));
        return (fwd, right);
    }
}

/// <summary>Free noclip camera.</summary>
public sealed class FlyController : IPreviewController
{
    public Vector3 EyePosition { get; private set; }
    public float Yaw { get; private set; }
    public float Pitch { get; private set; }
    public float Speed = 12f, MouseSensitivity = 0.15f;
    public string Hud => $"FLY  {Speed:0} m/s   [WASD] move  [Space/C] up/down  [Shift] fast  [Esc] exit";

    public FlyController(Vector3 eye, float yaw, float pitch) { EyePosition = eye; Yaw = yaw; Pitch = pitch; }

    public void Update(float dt, ControlInput input)
    {
        Yaw -= input.MouseDX * MouseSensitivity;
        Pitch = Math.Clamp(Pitch - input.MouseDY * MouseSensitivity, -89f, 89f);
        float y = Yaw * MathUtil.Deg2Rad, p = Pitch * MathUtil.Deg2Rad;
        var fwd = new Vector3(-MathF.Sin(y) * MathF.Cos(p), MathF.Sin(p), -MathF.Cos(y) * MathF.Cos(p));
        var right = new Vector3(MathF.Cos(y), 0, -MathF.Sin(y));
        var move = fwd * input.Forward + right * input.Right + Vector3.UnitY * input.Up;
        EyePosition += move * Speed * (input.Sprint ? 4 : 1) * dt;
    }
}

/// <summary>
/// Arcade car: four ground probes for suspension height and tilt, simple grip model, sphere collision for walls.
/// Only meant to give a feel for road widths, ramps and distances.
/// </summary>
public sealed class DriveController : IPreviewController
{
    private readonly CollisionWorld _world;
    private Vector3 _pos;           // chassis center at ride height
    private float _heading;         // degrees, 0 = -Z
    private float _speed;           // m/s along heading
    private float _vy;              // vertical velocity
    private bool _grounded;
    private float _camYaw, _camPitch = -12f;
    private Vector3 _up = Vector3.UnitY;

    public float MaxSpeed = 38f, Accel = 12f, BrakeDecel = 25f, Drag = 0.4f, SteerRate = 90f, RideHeight = 0.6f, Gravity = 18f;
    public float Width = 1.8f, Length = 4.2f;

    public DriveController(CollisionWorld world, Vector3 pos, float heading)
    {
        _world = world; _pos = pos + new Vector3(0, RideHeight, 0); _heading = heading;
    }

    public Vector3 Position => _pos;
    public float Heading => _heading;
    public Vector3 Up => _up;

    // Chase camera behind and above the car.
    public Vector3 EyePosition
    {
        get
        {
            float y = (_heading + _camYaw) * MathUtil.Deg2Rad;
            var back = new Vector3(MathF.Sin(y), 0, MathF.Cos(y));
            return _pos + back * 7.5f + new Vector3(0, 2.8f, 0);
        }
    }
    public float Yaw => _heading + _camYaw;
    public float Pitch => _camPitch;
    public string Hud => $"DRIVE  {MathF.Abs(_speed) * 3.6f:0} km/h  {(_grounded ? "" : "AIR")}   [W/S] throttle/brake  [A/D] steer  [Space] handbrake  [Esc] exit";

    public void Update(float dt, ControlInput input)
    {
        dt = MathF.Min(dt, 0.05f);
        _camYaw = Math.Clamp(_camYaw - input.MouseDX * 0.1f, -120, 120);
        _camYaw *= MathF.Max(0, 1 - dt * 1.5f); // drift back behind the car
        _camPitch = Math.Clamp(_camPitch - input.MouseDY * 0.1f, -60, 20);

        if (_grounded)
        {
            if (input.Forward > 0) _speed += Accel * input.Forward * dt;
            else if (input.Forward < 0) _speed += (_speed > 0.5f ? -BrakeDecel : -Accel * 0.6f) * -input.Forward * dt;
            if (input.Brake) _speed = MoveTowards(_speed, 0, BrakeDecel * dt);
            _speed -= _speed * Drag * dt;
            _speed = Math.Clamp(_speed, -MaxSpeed * 0.3f, MaxSpeed);
            float steerFactor = Math.Clamp(MathF.Abs(_speed) / 6f, 0, 1) * (1 - 0.5f * Math.Clamp(MathF.Abs(_speed) / MaxSpeed, 0, 1));
            _heading -= input.Right * SteerRate * steerFactor * MathF.Sign(_speed) * dt;
        }

        var (fwd, _) = WalkController.FlatAxes(_heading);
        _pos += fwd * _speed * dt;
        _vy -= Gravity * dt;
        _pos.Y += _vy * dt;

        // Ground probes at the four wheels.
        var (f, r) = WalkController.FlatAxes(_heading);
        var hl = Length * 0.4f; var hw = Width * 0.45f;
        Vector3[] wheels = { _pos + f * hl + r * hw, _pos + f * hl - r * hw, _pos - f * hl + r * hw, _pos - f * hl - r * hw };
        var hits = new float?[4];
        int hitCount = 0; float avgGround = 0;
        for (int i = 0; i < 4; i++)
        {
            var hit = _world.Raycast(new Ray(wheels[i] + new Vector3(0, 1.5f, 0), -Vector3.UnitY), 1.5f + RideHeight + 0.3f);
            if (hit.HasValue)
            {
                hits[i] = wheels[i].Y + 1.5f - hit.Value.Distance;
                avgGround += hits[i]!.Value; hitCount++;
            }
        }
        _grounded = false;
        if (hitCount > 0)
        {
            avgGround /= hitCount;
            float target = avgGround + RideHeight;
            if (_pos.Y <= target + 0.05f)
            {
                _pos.Y = target;
                if (_vy < 0) _vy = 0;
                _grounded = true;
            }
            if (hitCount == 4)
            {
                // Tilt from the wheel heights.
                var front = (hits[0]!.Value + hits[1]!.Value) * 0.5f; var rear = (hits[2]!.Value + hits[3]!.Value) * 0.5f;
                var rightH = (hits[0]!.Value + hits[2]!.Value) * 0.5f; var leftH = (hits[1]!.Value + hits[3]!.Value) * 0.5f;
                var fv = Vector3.Normalize(f * (hl * 2) + new Vector3(0, front - rear, 0));
                var rv = Vector3.Normalize(r * (hw * 2) + new Vector3(0, rightH - leftH, 0));
                _up = Vector3.Normalize(Vector3.Lerp(_up, Vector3.Normalize(Vector3.Cross(rv, fv)), MathF.Min(1, dt * 10)));
            }
        }

        // Wall collision: spheres at front, middle and back of the body.
        foreach (var off in new[] { hl, 0f, -hl })
        {
            var c = _pos + f * off + new Vector3(0, 0.3f, 0);
            var resolved = _world.ResolveSphere(c, Width * 0.5f, out var n, out var hit);
            if (!hit) continue;
            var push = resolved - c;
            push.Y = 0; // ground handled by probes
            if (push.LengthSquared() < 1e-8f) continue;
            _pos += push;
            var pn = Vector3.Normalize(push);
            float into = Vector3.Dot(fwd * _speed, pn);
            if (into < 0) _speed *= 0.5f; // scrape
        }
        if (_world.TriangleCount > 0 && _pos.Y < _world.Bounds.Min.Y - 100) { _pos.Y = _world.Bounds.Max.Y + 5; _vy = 0; }
    }

    private static float MoveTowards(float v, float target, float delta) =>
        MathF.Abs(target - v) <= delta ? target : v + MathF.Sign(target - v) * delta;
}
