using System;
using System.Windows.Markup;

namespace ChojemaTickerBar;

// XAML form of UiText.T: {local:T '한국어', 'English'}
internal sealed class TExtension(string korean, string english) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => UiText.T(korean, english);
}
