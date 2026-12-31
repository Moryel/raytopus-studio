using System.Windows.Markup;

namespace RaytopusStudio;

public sealed class TExtension(string text) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider services) => T(text);
}
