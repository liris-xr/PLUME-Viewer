using System;

namespace PLUME.Viewer.Player
{
    /// <summary>
    /// Parses the GUIDs identifying recorded objects, several per replayed sample.
    /// </summary>
    public static class RecordGuid
    {
        /// <summary>
        /// Parses a GUID written by the recorder: the "D" format (32 hexadecimal digits in groups of 8-4-4-4-12) is
        /// decoded directly, several times faster than <see cref="Guid.Parse(string)"/>, which detects the format.
        /// Any other input is left to <see cref="Guid.Parse(string)"/>, with its results and exceptions.
        /// </summary>
        public static Guid Parse(string s)
        {
            if (s == null || s.Length != 36 || s[8] != '-' || s[13] != '-' || s[18] != '-' || s[23] != '-')
                return Guid.Parse(s);

            var valid = true;
            var a = (int)ParseHex(s, 0, 8, ref valid);
            var b = (short)ParseHex(s, 9, 4, ref valid);
            var c = (short)ParseHex(s, 14, 4, ref valid);
            var d = (byte)ParseHex(s, 19, 2, ref valid);
            var e = (byte)ParseHex(s, 21, 2, ref valid);
            var f = (byte)ParseHex(s, 24, 2, ref valid);
            var g = (byte)ParseHex(s, 26, 2, ref valid);
            var h = (byte)ParseHex(s, 28, 2, ref valid);
            var i = (byte)ParseHex(s, 30, 2, ref valid);
            var j = (byte)ParseHex(s, 32, 2, ref valid);
            var k = (byte)ParseHex(s, 34, 2, ref valid);

            return valid ? new Guid(a, b, c, d, e, f, g, h, i, j, k) : Guid.Parse(s);
        }

        private static uint ParseHex(string s, int start, int length, ref bool valid)
        {
            uint value = 0;

            for (var index = start; index < start + length; index++)
            {
                var ch = s[index];
                uint digit;

                if (ch >= '0' && ch <= '9')
                    digit = (uint)(ch - '0');
                else if (ch >= 'a' && ch <= 'f')
                    digit = (uint)(ch - 'a' + 10);
                else if (ch >= 'A' && ch <= 'F')
                    digit = (uint)(ch - 'A' + 10);
                else
                {
                    valid = false;
                    return 0;
                }

                value = (value << 4) | digit;
            }

            return value;
        }
    }
}
