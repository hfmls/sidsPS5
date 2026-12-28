using SidsPS5.Core;

namespace SidsPS5.Tests
{
    class VersionsTests
    {
        public void ComparesNumbersAndSuffixes()
        {
            Check.Equal(-1, Versions.Compare("1.2", "v1.10"));
            Check.Equal(0, Versions.Compare("01.000.004", "v1.0.4"));
            Check.Equal(0, Versions.Compare("1.2", "1.2.0"));
            Check.Equal(-1, Versions.Compare("2.5", "2.5B"));
            Check.Equal(-1, Versions.Compare("1.17beta13b", "1.17"));
            Check.Equal(-1, Versions.Compare("1.17beta9", "1.17beta13"));
            Check.Equal(null, Versions.Compare("1.2custom", "1.2other"));
            Check.Equal(null, Versions.Compare("abc", "1.2"));
            Check.Equal(0, Versions.Compare("1.2", "PS5X360 v1.2"));
            Check.Equal(-1, Versions.Compare("1.17beta13", "1.17beta13b"));
            Check.Equal(-1, Versions.Compare("0.9.1-pre", "0.9.1"));
            Check.Equal(-1, Versions.Compare("0.9.0", "0.9.1-pre"));
            Check.Equal(-1, Versions.Compare("1.0-beta.2", "1.0-rc.1"));
            Check.Equal(null, Versions.Compare("0.0.10", "0.0.10-release.2"));
            Check.Equal(null, Versions.Compare("", "1.2"));
            Check.Equal(null, Versions.Compare(null, null));
        }

        public void NormalizesFirmware()
        {
            Check.Equal("13.60", Versions.NormalizeFirmware("13.6"));
            Check.Equal("4.03", Versions.NormalizeFirmware("4.03"));
            Check.Equal("12.00", Versions.NormalizeFirmware(" FW 12,00 "));
            Check.Equal("12.00", Versions.NormalizeFirmware("12.00.00.40-00.00.00.0.1"));
            Check.Equal(null, Versions.NormalizeFirmware("12"));
            Check.Equal(null, Versions.NormalizeFirmware(null));
            Check.Equal(null, Versions.NormalizeFirmware("treze"));
        }
    }
}
