namespace JiaoLongControl.Server.Core.Models
{
    /// <summary>
    /// 噪音封顶的状态快照。
    /// Enabled = 配置意图(要不要封顶); Applied = 本进程是否真的把 EC 温度墙下发成功。
    /// 两者分开是有必要的: 界面能显示"已开启"却实际没有降频, 是比崩溃更难查的故障。
    /// </summary>
    [System.Runtime.InteropServices.ComVisible(true)]
    public class NoiseCeilingInfo
    {
        public bool Enabled { get; set; }
        public bool Applied { get; set; }
        public int RpmCap { get; set; }
        public int TempWallC { get; set; }
    }
}
