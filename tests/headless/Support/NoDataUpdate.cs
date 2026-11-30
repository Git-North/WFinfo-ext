// The watch updates the item data at its start. A test must not reach the real
// sites, so the whole test run switches that off; DataUpdateTests turns it on
// with a stand-in. A runner a test starts as a process inherits it.
// [Claude Sonnet 5.5, 2026-11-30]

using System;
using System.Runtime.CompilerServices;
using WFInfo.Scan;

namespace WFInfo.Headless.Tests
{
    internal static class NoDataUpdate
    {
        [ModuleInitializer]
        internal static void Off() => Environment.SetEnvironmentVariable(DataUpdate.Variable, "off");
    }
}
