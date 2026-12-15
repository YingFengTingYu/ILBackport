#if WP7
// Debug.WriteLine is conditional even when called via a Trace redirect.
#define DEBUG
namespace ILBackport
{
    // Opt in per signature through RedirectCalls. WP7 has no Trace listeners.
    public static class PhoneDiagnostics
    {
        public static void WriteLine(string message) => System.Diagnostics.Debug.WriteLine(message);
        public static void WriteLine(object value) => System.Diagnostics.Debug.WriteLine(value);
        public static void TraceError(string message) => System.Diagnostics.Debug.WriteLine("Error: " + message);
        public static void TraceWarning(string message) => System.Diagnostics.Debug.WriteLine("Warning: " + message);
    }
}
#endif
