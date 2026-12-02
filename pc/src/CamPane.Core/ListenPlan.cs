// 待ち受けの計画(TabSpan の FR-2・INV-3): lanEnabled が偽なら 127.0.0.1 の TCP だけ、真なら 0.0.0.0 の TCP と UDP(探索)。
// DeskSlate 9965eec から写した(元は TabSpan)。番号は断りが無ければ TabSpan の仕様書の物。
using System.Net;

namespace CamPane.Core;

public sealed record ListenPlan(IPAddress TcpAddress, bool Udp);

public static class ListenPlanner
{
    public static ListenPlan For(bool lanEnabled) => lanEnabled ? new(IPAddress.Any, true) : new(IPAddress.Loopback, false);
}
