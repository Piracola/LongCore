using System.Runtime.InteropServices;

namespace JiaoLongControl.Server.Core.Native;

/// <summary>读取当前电源计划的处理器设置，避免每次进入概览都创建 powercfg 子进程。</summary>
internal static class ProcessorPowerSettings
{
    // Windows SDK winnt.h: GUID_PROCESSOR_SETTINGS_SUBGROUP / FREQUENCY_LIMIT / PERF_BOOST_MODE
    private static readonly Guid Processor = new("54533251-82be-4824-96c1-47b60b740d00");
    internal static readonly Guid FrequencyLimit = new("75b0ae3f-bce0-45a7-8c89-c9611c25e100");
    internal static readonly Guid BoostMode = new("be337238-0d82-4146-a960-4f3749d470c7");

    internal static bool TryRead(Guid setting, out uint ac, out uint dc)
    {
        ac = dc = 0;
        try
        {
            if (PowerGetActiveScheme(0, out var scheme) != 0 || scheme == 0)
                return false;
            try
            {
                // 两侧必须来自同一计划。只读到一侧时让调用方整对回退，不能把缺失值当成 0。
                if (PowerReadACValueIndex(0, scheme, in Processor, in setting, out var acValue) != 0 ||
                    PowerReadDCValueIndex(0, scheme, in Processor, in setting, out var dcValue) != 0)
                    return false;
                ac = acValue;
                dc = dcValue;
                return true;
            }
            finally
            {
                LocalFree(scheme);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return false;
        }
    }

    [DllImport("PowrProf.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint PowerGetActiveScheme(nint root, out nint scheme);

    [DllImport("PowrProf.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint PowerReadACValueIndex(nint root, nint scheme, in Guid subgroup, in Guid setting, out uint value);

    [DllImport("PowrProf.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint PowerReadDCValueIndex(nint root, nint scheme, in Guid subgroup, in Guid setting, out uint value);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint LocalFree(nint memory);
}
