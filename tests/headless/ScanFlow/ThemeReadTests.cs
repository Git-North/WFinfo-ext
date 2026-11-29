// WFInfo's own extraction: an exception on every theme is a failed read, not "no
// reward screen". Why a delegate: the real read needs Tesseract and a Bitmap.
// [Claude Sonnet 5.5, 2026-11-30]

using System;
using System.Collections.Generic;
using System.Linq;
using WFInfo.Scan;
using Xunit;

namespace WFInfo.Headless.Tests
{
    public sealed class ThemeReadTests
    {
        private static readonly WFtheme[] Themes = ScanOptions.ThemeCandidates().Take(3).ToArray();

        private static ScanRunner.ThemeRead Read(Func<WFtheme?, List<string>> read, WFtheme? pinned = null) =>
            ScanRunner.TryThemes(read, Themes[0], pinned, Themes);

        private static List<string> Throw(string text) => throw new InvalidOperationException(text);

        // Fails if a broken OCR reads as "nothing found" again, or one wrong
        // theme's throw hides a normal empty screen. [Claude Sonnet 5.5, 2026-11-30]
        [Fact]
        public void It_failed_only_when_every_try_threw()
        {
            int n = 0;
            ScanRunner.ThemeRead all = Read(_ => Throw("boom " + ++n));
            Assert.Equal("boom 1", all.Failure.Message);
            Assert.Equal(3, all.Tries);

            Assert.Null(Read(theme => theme == null ? Throw("x") : new List<string>()).Failure);
            Assert.Null(Read(_ => new List<string>()).Failure);
        }

        [Fact]
        public void Parts_after_a_throw_win()
        {
            ScanRunner.ThemeRead read = Read(theme =>
                theme == Themes[2] ? new List<string> { "Forma Blueprint" } : Throw("x"));
            Assert.Equal(new[] { "Forma Blueprint" }, read.Parts);
            Assert.Equal(Themes[2], read.Theme);
            Assert.Null(read.Failure);
        }

        [Fact]
        public void A_pinned_theme_is_the_only_try()
        {
            ScanRunner.ThemeRead read = Read(_ => Throw("pinned"), Themes[1]);
            Assert.Equal(1, read.Tries);
            Assert.Equal(Themes[1], read.Theme);
            Assert.Equal("pinned", read.Failure.Message);
        }
    }
}
