using System.Runtime.InteropServices;
using JiaoLongControl.Server.Core.Models;
using JiaoLongControl.Server.Core.Services;
using JiaoLongControl.Server.Core.Utils;

namespace JiaoLongControl.Server.Core.Controllers
{
    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.AutoDual)]
    public class LogoLightController
    {
        public CommandResult Get()
        {
            // 关闭也是一次成功的查询。无效读数不能作为还原成功的依据。
            var state = (ResultState)MethodServices.GetValue<byte>(MethodName.Ambientlight);
            if (state is not (ResultState.ON or ResultState.OFF))
                return new CommandResult(false, "未能读取顶盖 Logo 灯状态");
            return new CommandResult(true, "读取成功", (byte)state);
        }

        public CommandResult Set(ResultState state)
        {
            var res =  MethodServices.SetValue(MethodName.Ambientlight, state);
            return new CommandResult(res, res ? "设置成功" : "设置失败");
        }
    }
}
