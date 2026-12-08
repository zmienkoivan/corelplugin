using System;
using System.Collections;
using System.Linq;
using System.Text;

namespace VanyaTools.Updater
{
    internal static class ReplicateTextOutput
    {
        internal static bool TryRead(object output, out string text)
        {
            return TryRead(output, out text, out _);
        }

        internal static bool TryRead(object output, out string text, out bool unsupportedFormat)
        {
            text = output as string;
            unsupportedFormat = false;
            if (output is IList chunks)
            {
                var builder = new StringBuilder();
                foreach (object chunk in chunks)
                {
                    if (!(chunk is string value)) { unsupportedFormat = true; return false; }
                    builder.Append(value);
                }
                text = builder.ToString();
            }
            else if (output != null && text == null) unsupportedFormat = true;
            if (text != null && text.Any(c => c != '\uFEFF' && !Char.IsWhiteSpace(c))) return true;
            text = null;
            return false;
        }
    }
}
