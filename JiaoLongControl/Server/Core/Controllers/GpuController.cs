using System.Runtime.InteropServices;
using JiaoLongControl.Server.Core.Models;
using JiaoLongControl.Server.Core.Services;
using JiaoLongControl.Server.Core.Utils;

namespace JiaoLongControl.Server.Core.Controllers
{
    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.AutoDual)]
    public class GpuController
    {

        public CommandResult Get()
        {
            // 按枚举读取会把失败的默认值 0 误认成混合输出。
            var mode = (GpuMode)MethodServices.GetValue<byte>(MethodName.GpuMode);
            if (mode is not (GpuMode.HybridMode or GpuMode.DiscreteMode))
                return new CommandResult(false, "未能读取显卡输出模式");
            return new CommandResult(true, "读取成功", (byte)mode);
        }

        public CommandResult Set(GpuMode mode)
        {
            var res =  MethodServices.SetValue(MethodName.GpuMode, mode);
            return new CommandResult(res, res ? "设置成功" : "设置失败");
        }
    }
    
}
