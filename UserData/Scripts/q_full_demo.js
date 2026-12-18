// ═══ 示例1:等 Q 能量满 → 放大招 ═══
// 数据源:automation.QReady(感知快照,由触发器/战斗策略管线刷新)
// 注意:若没有任何触发器/战斗策略在后台跑,快照可能不刷新,
//       QReady 会一直是 false → 超时退出(这不是 bug,是数据源没喂)

var timeoutMs = 15000;   // 最多等 15 秒
var interval  = 200;     // 每 200ms 查一次

log.info("开始等 Q 能量……");
var deadline = Date.now() + timeoutMs;
var casted = false;

while (Date.now() < deadline) {
    if (automation.QReady) {
        log.info("Q 满了(亮度=" + automation.QBright.toFixed(2) + "),放大招!");
        automation.PressQ();   // 专用放大招:按Q并记录时刻(Q动画宽限判定依赖它)
        casted = true;
        break;
    }
    sleep(interval);
}

if (!casted) log.error("15 秒内 Q 没满,退出(若一直没反应,确认触发器/战斗策略在运行)");
