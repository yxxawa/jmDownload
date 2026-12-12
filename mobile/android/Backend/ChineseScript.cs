using Android.Icu.Text;
using Android.OS;

namespace DesktopShell.NativeBackend;

internal static class ChineseScript
{
    public static string Convert(string text, bool toSimplified)
    {
        if (string.IsNullOrEmpty(text) || Build.VERSION.SdkInt < BuildVersionCodes.Q) return text;
        try
        {
            // Each call owns its native peer; concurrent album workers never share ICU state.
            using var converter = Transliterator.GetInstance(toSimplified ? "Traditional-Simplified" : "Simplified-Traditional");
            var result = converter?.Transliterate(text);
            return string.IsNullOrEmpty(result) ? text : result;
        }
        catch (Java.Lang.RuntimeException error)
        {
            Android.Util.Log.Warn("JmDownload", "繁简转换不可用，保留原文: " + error.Message);
            return text;
        }
    }
}
