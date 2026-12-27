using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using JiaoLongControl.Server.Core.Native;
using JiaoLongControl.Server.Core.Utils;

namespace JiaoLongControl.Server.Core.Controllers;

[ComVisible(true)]
[ClassInterface(ClassInterfaceType.AutoDual)]
public class PowerController
{
    public CommandResult SetCPUMaxFrequency(uint mhz)
    {
        var commands = new[]
        {
            "/overlaysetactive overlay_scheme_none",
            "/attributes SUB_PROCESSOR 75b0ae3f-bce0-45a7-8c89-c9611c25e100 -ATTRIB_HIDE",
            $"/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCFREQMAX {mhz}",
            $"/setdcvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCFREQMAX {mhz}",
            "/setactive SCHEME_CURRENT"
        };
        foreach (var cmd in commands)
        {
            var result = RunPowerCfg(cmd);
            if (!result.Success)
            {
                return result;
            }
        }
        return new CommandResult(true, $"CPU 最大频率已限制为 {mhz} MHz");
    }

    public CommandResult ResetCPUMaxFrequency()
    {
        var commands = new[]
        {
            "/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCFREQMAX 0",
            "/setdcvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCFREQMAX 0",
            "/setactive SCHEME_CURRENT"
        };
        foreach (var cmd in commands)
        {
            var result = RunPowerCfg(cmd);
            if (!result.Success)
            {
                return result;
            }
        }
        return new CommandResult(true, "CPU 频率限制已取消");
    }

    public CommandResult DisableTurbo()
    {
        var commands = new[]
        {
            "/attributes SUB_PROCESSOR be337238-0d82-4146-a960-4f3749d470c7 -ATTRIB_HIDE",
            "/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PERFBOOSTMODE 0",
            "/setdcvalueindex SCHEME_CURRENT SUB_PROCESSOR PERFBOOSTMODE 0",
            "/setactive SCHEME_CURRENT"
        };
        foreach (var cmd in commands)
        {
            var result = RunPowerCfg(cmd);
            if (!result.Success)
            {
                return result;
            }
        }
        return new CommandResult(true, "睿频已禁用");
    }

    public CommandResult EnableTurbo()
    {
        var commands = new[]
        {
            "/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PERFBOOSTMODE 2",
            "/setdcvalueindex SCHEME_CURRENT SUB_PROCESSOR PERFBOOSTMODE 2",
            "/setactive SCHEME_CURRENT"
        };
        foreach (var cmd in commands)
        {
            var result = RunPowerCfg(cmd);
            if (!result.Success)
            {
                return result;
            }
        }
        return new CommandResult(true, "睿频已开启");
    }

    public CommandResult GetCPUMaxFrequency()
    {
        if (!ProcessorPowerSettings.TryRead(ProcessorPowerSettings.FrequencyLimit, out var ac, out var dc) &&
            !TryQueryHexPair("/query SCHEME_CURRENT SUB_PROCESSOR PROCFREQMAX", out ac, out dc, out var error))
            return new CommandResult(false, error);

        // Data 必须是**带名字的属性**。值元组只有字段, 而 System.Text.Json 默认不序列化字段 ——
        // 真机回给前端的是 {}, 前端却按 { ac, dc } 取值, 于是看板里「最大频率上限」「关闭睿频」
        // 两行永远读不到(单测与截图脚本的 mock 返回 { ac, dc }, 才是绿的)。
        return new CommandResult(true, "ok", new { ac, dc });
    }

    public CommandResult GetTurboEnabled()
    {
        if (!ProcessorPowerSettings.TryRead(ProcessorPowerSettings.BoostMode, out var acVal, out var dcVal) &&
            !TryQueryHexPair("/query SCHEME_CURRENT SUB_PROCESSOR PERFBOOSTMODE", out acVal, out dcVal, out var error))
            return new CommandResult(false, error);

        return new CommandResult(true, "ok", new { ac = acVal != 0, dc = dcVal != 0 });
    }

    /// <summary>进程内读睿频原始模式值(PERFBOOSTMODE: 0=关 1=高效 2=激进), 供看门狗按原值分侧恢复。</summary>
    internal bool TryGetTurboModes(out uint ac, out uint dc)
        => TryQueryHexPair("/query SCHEME_CURRENT SUB_PROCESSOR PERFBOOSTMODE", out ac, out dc, out _);

    /// <summary>
    /// 按侧写睿频模式。看门狗释放时按触发前的原值恢复 —— 直接调 EnableTurbo 会把两侧
    /// 一律写成 2, 把"AC 开 / 电池关"或"高效(1)"悄悄改掉。
    /// </summary>
    internal CommandResult SetTurboModes(uint acMode, uint dcMode)
    {
        var commands = new[]
        {
            "/attributes SUB_PROCESSOR be337238-0d82-4146-a960-4f3749d470c7 -ATTRIB_HIDE",
            $"/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PERFBOOSTMODE {acMode}",
            $"/setdcvalueindex SCHEME_CURRENT SUB_PROCESSOR PERFBOOSTMODE {dcMode}",
            "/setactive SCHEME_CURRENT"
        };
        foreach (var cmd in commands)
        {
            var result = RunPowerCfg(cmd);
            if (!result.Success)
                return result;
        }
        return new CommandResult(true, "睿频模式已按原值恢复");
    }

    /// <summary>跑一次 powercfg 查询并解析末尾两个十六进制值(AC/DC); 失败原因走 <paramref name="error"/>。</summary>
    private bool TryQueryHexPair(string arguments, out uint ac, out uint dc, out string error)
    {
        ac = 0;
        dc = 0;

        var result = RunPowerCfgWithOutput(arguments);
        if (!result.Success)
        {
            error = result.Message;
            return false;
        }

        if (!TryParseLastTwoHex((string)result.Data!, out ac, out dc))
        {
            error = "解析失败";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private CommandResult RunPowerCfg(string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powercfg",
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var process = Process.Start(psi);
            string output = process!.StandardOutput.ReadToEnd();
            string error = process.StandardError.ReadToEnd();
            process.WaitForExit(5000);

            if (process.ExitCode != 0)
            {
                return new CommandResult(false, $"[PowerController] powercfg {arguments} 失败: {error}");
            }
        }
        catch (Exception ex)
        {
            return new CommandResult(false, $"[PowerController] 执行 powercfg 异常: {ex.Message}");
        }

        return new CommandResult(true, "执行成功");
    }

    private CommandResult RunPowerCfgWithOutput(string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powercfg",
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var process = Process.Start(psi);
            string output = process!.StandardOutput.ReadToEnd();
            string error = process.StandardError.ReadToEnd();
            process.WaitForExit(5000);

            if (process.ExitCode != 0)
            {
                return new CommandResult(false, $"powercfg {arguments} 失败: {error}");
            }

            return new CommandResult(true, "ok", output);
        }
        catch (Exception ex)
        {
            return new CommandResult(false, $"执行 powercfg 异常: {ex.Message}");
        }
    }

    private bool TryParseLastTwoHex(string output, out uint ac, out uint dc)
    {
        ac = 0;
        dc = 0;
        var matches = Regex.Matches(output, @"0x[0-9a-fA-F]+");
        if (matches.Count < 2)
            return false;
        ac = Convert.ToUInt32(matches[matches.Count - 2].Value, 16);
        dc = Convert.ToUInt32(matches[matches.Count - 1].Value, 16);
        return true;
    }
}
