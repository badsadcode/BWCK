namespace BWCK.Core.Model;

/// <summary>Inspector hint: numeric range for sliders/clamping.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class RangeAttribute : Attribute
{
    public double Min { get; }
    public double Max { get; }
    public RangeAttribute(double min, double max) { Min = min; Max = max; }
}

/// <summary>Inspector hint: the string is a path to an asset (shows a browse button).</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class AssetPathAttribute : Attribute
{
    public string Filter { get; }
    public AssetPathAttribute(string filter) { Filter = filter; }
}

/// <summary>Inspector hint: the string is the name of a material in the scene's material library.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class MaterialNameAttribute : Attribute { }

/// <summary>Inspector hint: the string is an entity class name.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class EntityClassAttribute : Attribute { }

/// <summary>String property edited in a multi-line text box.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class MultilineAttribute : Attribute { }
