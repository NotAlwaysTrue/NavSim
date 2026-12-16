# NavSim 使用与地图加载

[项目首页](../README.md) · [训练与游戏接入](Training.md)

NavSim 在一个独立的 C# 进程里推进 2v2 对局。它从 NavLab 的指定两层读取几何和交互点，用 AAF 调度模拟角色、PFO 计算路径。Python 负责策略推理和浏览器控制。**训练时不用启动游戏**。游戏目录只供构建和运行时解析依赖。

## 选择入口

| 想做的事 | 入口 | 需要什么 |
| --- | --- | --- |
| 看已有对局，检查某一帧 | 打开 `results/NavSim.html` | 运行 `publish.py` 后生成的单个网页 |
| 验证地图、PFO 和 AAF 调度 | `.\Run.ps1` | Windows、.NET 8 SDK、游戏目录、NavLab ZIP |
| 操作角色、更改门状态 | 双击 [Start.cmd](../Start.cmd) 或运行 `.\Start.ps1` | 上述环境、Python、NumPy、两份模型 |
| 确认已有回放、实时调度和路径恢复逻辑 | `.\Start.ps1 -Check` | 上述环境与 `results/replays.json` |
| 批量采样、训练或评测 | [训练文档](Training.md) | 不用浏览器，也不用启动实时界面 |

以下命令都在仓库根目录或解压后的 `NavSim` 目录运行。源码仓库忽略生成目录 `results/`。如果从 Git 克隆，请先按下一节构建，再执行一次训练。分发包已包含网页、回放和完整模型。独立的游戏 Mod 用自身的嵌入权重，不需要这里的回放。

## 加载随附实验使用的地图

1. 找到原始地图压缩包。默认文件名为 `$HOME\Downloads\AAF-PFO-NavLab (2).zip`。不要把它解压后直接传入文件夹。地图由作者另行提供。
2. 指定游戏安装目录与 Python 解释器。下面按本机路径填写，换环境时只需要改这三个变量。
3. 先运行 C# 检查，再启动浏览器。首次构建会下载指定提交的 AAF、PFO 源码并还原 NuGet 包。源码缓存保存在 `.cache` 或共享缓存内，版本和 SHA-256 固定在 [Run.ps1](../Run.ps1)。

```powershell
$game = 'D:\SteamLibrary\steamapps\common\Barotrauma'
$map = Join-Path $HOME 'Downloads\AAF-PFO-NavLab (2).zip'
$py = 'C:\ProgramData\anaconda3\python.exe'

# 仅在该解释器缺少 NumPy 时需要安装
& $py -m pip install numpy
.\Run.ps1 -GameDir $game -Map $map
.\Start.ps1 -GameDir $game -Map $map -Python $py
```

实时模式默认读 `results/mask.npz` 和 `results/kd_full.npz`。如果只拿到源码，或想换一组权重，完成上面的 `Run.ps1` 后执行下列命令。每组使用独立目录，便于保留参照实验。

```powershell
& $py train.py --game $game --map $map --backend aaf --out results/my-run
& $py live.py --game $game --map $map --out results/my-run --open
```

`Start.ps1` 会自动选择本机 Anaconda 或 PATH 中的 Python。自定义 `--out` 时直接用 `live.py`。页面由本地回环地址提供，一个进程对应一个对局，避免在多个标签页同时操作。关闭页面后在控制台按 Ctrl+C 退出。

### ZIP 内部结构

[DeckMap 构造函数](../Map.cs) 先按精确名称查找以下条目，再解开内层 GZip 并读取 XML。外层 ZIP 可以改名，内层名称和大小写要一致。纯 `.sub`、文件夹、Steam 工坊目录以及多套一层文件夹的 ZIP 都不能直接传给当前加载器。

```text
任意外层文件名.zip
└── AAF-PFO-NavLab/
    └── AAF-PFO-NavLab.sub
```

可在 PowerShell 中用 `tar -tf $map` 查看条目。若只有**同一版本**的原始 `.sub`，可写成新的 ZIP。以下示例使用独占创建模式，目标已存在时将停止。

```powershell
$sub = 'D:\Maps\AAF-PFO-NavLab.sub'
$map = 'D:\Maps\NavLab-repacked.zip'
& $py -c "from zipfile import ZipFile; import sys; z=ZipFile(sys.argv[2],'x'); z.write(sys.argv[1],'AAF-PFO-NavLab/AAF-PFO-NavLab.sub'); z.close()" $sub $map
.\Run.ps1 -GameDir $game -Map $map
```

原始 ZIP 的 SHA-256 为 `4D5CF22454DF422CD678FCAB4CFCA14B8F2EBC09E73262DE8708A9E8BBBC0859`。重新打包后外层哈希会改变。加载器取用地图 XML，不加载 ZIP 中的其他插件与脚本。

## 在实时界面复现一次绕路

1. 勾选“仅导航”，将 A1 改派到“上右”，点击“按设置重开”。其余角色保留策略控制。“仅导航”关闭 HP 结算，占点和计时继续。
2. 播放到约 2.5 秒，暂停，选中门 414 并锁定。门控会推进一个物理帧，通道内有人时拒绝关门。关闭的门能被角色重新打开，锁定的门则从可用路线中排除。
3. 打开“显示路径”。观察 A1 的 PFO 查询计数、目标和状态。固定开局下可观察到经梯子 465 下行、通过下层、再经 466 上行的绕行。
4. 选择“全部交回策略”，角色轮到下一次决策时恢复网络指令。手工改派在下一次团队决策提交，改变梯子遮挡、前景或仅导航设置则需要重开。

每帧 1/16 秒，每次策略决策间隔 8 帧。每队每次更新一名角色，另一名延续旧目标。两名角色都可行动时，每人通常一秒获得一次新目标。控制界面单步一次走一帧，训练接口的 `step` 一次走八帧。

## 如何读回放

- 第一段记录的 5.50 秒，选 A1 → B2。B2 在 466 号梯子上，22/45 个格点可见，甲板 332 仍遮住参考线。切换方向后，可见比例可能改变。
- 绿色格点表示从选定角色看向目标框时可见的采样点。显示比例估计整个矩形的可见面积。结算另用固定参考线，还会检查距离、交互状态及本帧是否为结算帧。
- 细点线表示剩余路径，绘制时略有偏移。参考线通畅时为白色实线，受阻时为红色虚线。若沿途多个物体都遮挡，编号按检查顺序报告。
- “梯子遮挡”将梯子整体矩形视为不透明物。默认梯子透明，但关闭的舱盖和甲板仍然遮挡。前景是四个额外的实验矩形，角色可以从后方通过。角色之间无实体推挤。
- “PFO”列是累计查询次数。路径成功只代表找到路径。判断到站还要看动作是否进入“到达”。

## 换其他地图需要改什么

**当前仅支持这份 NavLab 的指定双层布局。** `-Map` 与 `--map` 选择文件，未实现任意潜艇自动烘焙。将另一艘船改名后装进 ZIP 仍会缺少对应实体或得到错误的路径。

| 数据 | 当前约定 | 移植时查看 |
| --- | --- | --- |
| 坐标与甲板 | 显示单位，Y 向上。路点高度 622、878，中心线范围 X 为 ±2020。XML 的 rect 为左、上、宽、高 | [Map.cs](../Map.cs) 中的 Rect、Point、Strip、Join |
| 甲板与房间 | 结构 330–334。按每段中点匹配唯一 Hull，当前共 8 个 | DeckMap、Geometry.Block |
| 上层路点 | 544、409、412、555、415、418、561、421、424、567，从左到右 | DeckMap.upper 与实体的 gap 属性 |
| 下层路点 | 545、556、562、568 | DeckMap.lower |
| 梯子与舱盖 | 543、554、560、566 为连接路点，读取 ladders、linkedto0、linkedto1 和 gap | Half、AddGate、[Physics.cs](../Physics.cs) 的 Climbing 与 Centerline |
| 门与观测 | 六扇门 408、411、414、417、420、423，再接四个舱盖 542、553、559、565 | [World.cs](../World.cs) 的 Observe 与 Prepare、训练场景的故障 ID、[live.py](../live.py) 中的范围 |
| 六个目标 | 下层左中右，再上层左中右。X 为 −544、0、544 | DeckMap.Goals、角色出生点、占点区、双方镜像及模型输入 |
| 可视化和回归 | 世界到屏幕转换、层高、选项、默认门号、预期绕行路线 | [viewer.html](../viewer.html)、[Program.cs](../Program.cs)、[checks.py](../checks.py) |

迁移时先做一段水平通路和一条跨层通路，确认两端落在可投影的通行带内，再加入可开门、锁门绕行和全封闭后的恢复。之后才调整模型的观测和动作。如果改变门的数量或目标语义，即使权重尺寸仍然相同，也要重新核对训练、浏览器和游戏接入三处的映射。

## 常见故障

| 现象 | 优先检查 |
| --- | --- |
| 载入阶段出现空引用或 GZip 异常 | ZIP 内路径、大小写、内层文件是否为 GZip 格式 |
| 缺少实体键或无法唯一匹配房间 | 对照地图版本、路点 ID、gap 和 linked 关系 |
| 启动时报缺少 DLL | 游戏目录应直接包含游戏 DLL。构建与运行使用相同的 `-GameDir` 和 `--game` |
| 找不到模型或回放 | 纯源码先训练。实时界面要有 mask 与 kd_full，完整检查还要有 replays.json |
| 实时界面看不到新的场景设置 | 先点“按设置重开”。独立 HTML 只播放录制数据 |
| 要切换地图或重新构建 | 先终止当前进程。地图在启动时加载，每次 reset 只重置局内状态 |

游戏内运行的 Mod 由游戏加载实际地图，在运行时定位通道。它不读取这个 ZIP。详见[从训练到 AAF](Training.md#部署到游戏内的-aaf-样例)。
