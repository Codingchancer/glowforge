using System.Globalization;

namespace GlowForge.Engine;

public abstract class Param
{
    public string Key, Label;
    public abstract string Save();
    public abstract void Load(string s);
}

public sealed class FloatParam : Param
{
    public float Min, Max, Value;
    public override string Save() => Value.ToString(CultureInfo.InvariantCulture);
    public override void Load(string s)
    {
        if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) Value = Math.Clamp(v, Min, Max);
    }
}

public sealed class ColorParam : Param
{
    public Color Value;
    public override string Save() => $"#{Value.R:X2}{Value.G:X2}{Value.B:X2}";
    public override void Load(string s)
    {
        try { Value = ColorTranslator.FromHtml(s); } catch { }
    }
}

public sealed class BoolParam : Param
{
    public bool Value;
    public override string Save() => Value ? "1" : "0";
    public override void Load(string s) => Value = s == "1";
}

public sealed class ChoiceParam : Param
{
    public string[] Options;
    public int Index;
    public override string Save() => Options[Index];
    public override void Load(string s)
    {
        int i = Array.IndexOf(Options, s);
        if (i >= 0) Index = i;
    }
}
