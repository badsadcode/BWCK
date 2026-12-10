using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using BWCK.Core.Geometry;
using BWCK.Core.Model;

namespace BWCK.Core.Serialization;

/// <summary>Vector3 as a compact JSON array [x, y, z].</summary>
public sealed class Vector3Converter : JsonConverter<Vector3>
{
    public override Vector3 Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var a = ReadNumbers(ref reader, 3);
        return new Vector3((float)a[0], (float)a[1], (float)a[2]);
    }

    public override void Write(Utf8JsonWriter writer, Vector3 value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(Math.Round(value.X, 5));
        writer.WriteNumberValue(Math.Round(value.Y, 5));
        writer.WriteNumberValue(Math.Round(value.Z, 5));
        writer.WriteEndArray();
    }

    internal static double[] ReadNumbers(ref Utf8JsonReader reader, int count)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("Expected array");
        var result = new double[count];
        int i = 0;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (i < count) result[i] = reader.GetDouble();
            i++;
        }
        return result;
    }
}

public sealed class Vector3dConverter : JsonConverter<Vector3d>
{
    public override Vector3d Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var a = Vector3Converter.ReadNumbers(ref reader, 3);
        return new Vector3d(a[0], a[1], a[2]);
    }

    public override void Write(Utf8JsonWriter writer, Vector3d value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(value.X);
        writer.WriteNumberValue(value.Y);
        writer.WriteNumberValue(value.Z);
        writer.WriteEndArray();
    }
}

/// <summary>Plane as [nx, ny, nz, d].</summary>
public sealed class Plane3dConverter : JsonConverter<Plane3d>
{
    public override Plane3d Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var a = Vector3Converter.ReadNumbers(ref reader, 4);
        return new Plane3d(new Vector3d(a[0], a[1], a[2]).Normalized(), a[3]);
    }

    public override void Write(Utf8JsonWriter writer, Plane3d value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(Math.Round(value.Normal.X, 12));
        writer.WriteNumberValue(Math.Round(value.Normal.Y, 12));
        writer.WriteNumberValue(Math.Round(value.Normal.Z, 12));
        writer.WriteNumberValue(Math.Round(value.Distance, 9));
        writer.WriteEndArray();
    }
}

public sealed class ColorRgbConverter : JsonConverter<ColorRgb>
{
    public override ColorRgb Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        ColorRgb.Parse(reader.GetString() ?? "#ffffff");

    public override void Write(Utf8JsonWriter writer, ColorRgb value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToHex());
}

/// <summary>Large float arrays (terrain heights) as base64 of little-endian float32 to keep files small.</summary>
public sealed class FloatArrayBase64Converter : JsonConverter<float[]>
{
    public override float[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.StartArray)
        {
            var list = new List<float>();
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray) list.Add(reader.GetSingle());
            return list.ToArray();
        }
        var bytes = reader.GetBytesFromBase64();
        return MemoryMarshal.Cast<byte, float>(bytes).ToArray();
    }

    public override void Write(Utf8JsonWriter writer, float[] value, JsonSerializerOptions options) =>
        writer.WriteBase64StringValue(MemoryMarshal.AsBytes(value.AsSpan()));
}
