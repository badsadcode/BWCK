using System.Numerics;
using BWCK.Core.Geometry;
using BWCK.Core.Model;

namespace BWCK.Core.Samples;

/// <summary>Built-in demo content (File ▸ New ▸ Demo map). Also used by the render smoke test.</summary>
public static class SampleMaps
{
    public static Scene CreateDemo()
    {
        var s = new Scene { Name = "Demo", Description = "A small room, a ramp, some stairs and a road. Press F5 to walk around." };
        s.Environment.FogMode = FogMode.Linear;
        s.Environment.FogStart = 60;
        s.Environment.FogEnd = 300;

        BrushNode Box(string name, Vector3d min, Vector3d max, string mat, SceneNode? parent = null)
        {
            var c = (min + max) * 0.5;
            var b = new BrushNode { Name = name, Position = c.ToVector3(), Brush = BrushPrimitives.Box(min - c, max - c, mat) };
            (parent ?? s.Root).AddChild(b);
            return b;
        }

        // Ground slab
        Box("Ground", new(-20, -0.5, -20), new(20, 0, 20), "dev_grid");

        // Room: hollowed box with a doorway carved out of the front wall.
        var room = new GroupNode { Name = "Room" };
        s.Root.AddChild(room);
        var shell = BrushPrimitives.Box(new(-5, 0, -8), new(5, 4, 0), "concrete");
        var walls = Csg.Hollow(shell, 0.3);
        var door = BrushPrimitives.Box(new(-1, 0.01, -0.5), new(1, 2.5, 0.5), "wood");
        int i = 0;
        foreach (var w in walls)
            foreach (var piece in Csg.Subtract(w, door))
            {
                var bb = piece.LocalBounds();
                // Skip the floor slab of the shell (the ground is already there) so the room sits on the ground.
                var center = Vector3d.From(bb.Center);
                piece.Translate(-center);
                room.AddChild(new BrushNode { Name = $"Wall {++i}", Position = center.ToVector3(), Brush = piece });
            }

        // Crate + pillars
        Box("Crate", new(2, 0, -6), new(3.2, 1.2, -4.8), "dev_orange");
        foreach (var x in new[] { -3.5, 3.5 })
        {
            var p = BrushPrimitives.Cylinder(new(-0.35, 0, -0.35), new(0.35, 4, 0.35), 12, "metal");
            room.AddChild(new BrushNode { Name = "Pillar", Position = new Vector3((float)x, 0, -2), Brush = p });
        }

        // Ramp and stairs outside
        var ramp = BrushPrimitives.Wedge(new(-2, 0, -4), new(2, 2, 4), "dev_blue");
        s.Root.AddChild(new BrushNode { Name = "Ramp", Position = new Vector3(10, 0, -4), Brush = ramp });
        var stairs = new GroupNode { Name = "Stairs", Position = new Vector3(-10, 0, -4) };
        s.Root.AddChild(stairs);
        foreach (var step in BrushPrimitives.Stairs(new(-1.5, 0, -3), new(1.5, 2, 3), 0.25, "wood"))
        {
            var c = Vector3d.From(step.LocalBounds().Center);
            step.Translate(-c);
            stairs.AddChild(new BrushNode { Name = "Step", Position = c.ToVector3(), Brush = step });
        }
        var platform = Box("Platform", new(-11.5, 1.75, -1), new(-8.5, 2, 2), "wood");
        _ = platform;

        // Lights
        room.AddChild(new LightNode { Name = "Room light", Position = new Vector3(0, 3.4f, -4), Color = ColorRgb.Parse("#ffd9a0"), Intensity = 2.5f, Range = 9 });
        s.Root.AddChild(new LightNode { Name = "Spot", Type = LightType.Spot, Position = new Vector3(10, 5, 3), Rotation = new Vector3(-55, 0, 0), Color = ColorRgb.Parse("#a0c8ff"), Intensity = 4, Range = 14, SpotAngle = 50 });

        // Entities
        s.Root.AddChild(new EntityNode { Name = "Player start", ClassName = "player_start", Position = new Vector3(0, 0, 6) });
        s.Root.AddChild(new EntityNode { Name = "Car", ClassName = "vehicle_spawn", Position = new Vector3(0, 0, 14), Rotation = new Vector3(0, -90, 0) });
        s.Root.AddChild(new EntityNode { Name = "Health", ClassName = "pickup", Position = new Vector3(-2, 0.25f, -6) });
        var trigger = new EntityNode { Name = "Room trigger", ClassName = "trigger_volume", Position = new Vector3(0, 0, -4) };
        trigger.Properties["target"] = "room_entered";
        s.Root.AddChild(trigger);
        trigger.AddChild(new BrushNode { Name = "Trigger volume", Role = BrushRole.Trigger, Position = new Vector3(0, 1.25f, 0), Brush = BrushPrimitives.Box(new(-4.5, -1.25, -3.5), new(4.5, 1.25, 3.5), "trigger") });

        // Outdoor: road loop and terrain around the slab
        s.Root.AddChild(new PathNode
        {
            Name = "Road", Purpose = "road", RoadWidth = 7, Closed = true,
            Points = { new(-16, 0.01f, 14), new(16, 0.01f, 14), new(16, 0.01f, 17), new(-16, 0.01f, 17) },
        });
        var terrain = new TerrainNode { Name = "Hills", Resolution = 65, Size = 160, Position = new Vector3(0, -0.6f, 0) };
        var rng = new Random(7);
        for (int k = 0; k < 40; k++)
        {
            var c = new Vector3(rng.Next(-75, 75), 0, rng.Next(-75, 75));
            if (MathF.Abs(c.X) < 30 && MathF.Abs(c.Z) < 30) continue;
            terrain.Sculpt(c, rng.Next(8, 22), rng.Next(2, 9), TerrainBrushMode.Raise);
        }
        s.Root.AddChild(terrain);
        return s;
    }
}
