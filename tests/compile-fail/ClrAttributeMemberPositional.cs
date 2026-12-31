namespace AttributeArguments;

public class ChoiceAttribute : System.Attribute
{
    public ChoiceAttribute() { }
    public ChoiceAttribute(string text) { }
    public ChoiceAttribute(string text, bool enabled) { }
    public string Name { get; set; }
}

public class FlagAttribute : System.Attribute
{
    public FlagAttribute(int code) { }
    public bool Enabled;
}

public class IntsAttribute : System.Attribute
{
    public int[] Values { get; set; }
}

public class MixedAttribute : System.Attribute
{
    public MixedAttribute(int code) { }
    public MixedAttribute(string text) { }
}
