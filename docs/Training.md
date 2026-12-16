# 从 NavSim 训练策略到接入 AAF

[项目首页](../README.md) · [仿真器与地图](Simulator.md) · [游戏内 Mod 源码](../NavSimAI/)

本文以随项目提供的 NumPy PPO 为例。换用 PyTorch、其他强化学习算法或手写策略时，保留观测编码、动作编号和时间步，就能复用相同的仿真器。学习算法只在训练端运行。游戏端加载策略参数，依据当前观测做前向推理。

## 1. 从一批对局开始

先按[地图说明](Simulator.md)构建 `NavSim.dll`。在 NavSim 目录使用 PowerShell，所有路径均可改为自己的安装位置。

```powershell
$game = 'D:\SteamLibrary\steamapps\common\Barotrauma'
$map = Join-Path $HOME 'Downloads\AAF-PFO-NavLab (2).zip'
$py = 'C:\ProgramData\anaconda3\python.exe'
.\Run.ps1 -GameDir $game -Map $map -BuildOnly

# 用一个独立目录保存本次训练、换边评测和回放
& $py train.py --game $game --map $map --backend aaf --seed 11 --batch 32 --updates 100 --out results/run11
# 只重新评测已有权重
& $py train.py --game $game --map $map --out results/run11 --eval-only
# 在浏览器看新模型控制角色
& $py live.py --game $game --map $map --out results/run11 --open
```

`aaf` 执行完整群组调度。`fast` 直接应用同一团队指令并保留一帧延迟，仍用 PFO 和相同结算。两种模式的训练入口都会在评测时核对两条路径。默认一轮有 32 局，支持 1–128 局。一次训练依次生成四个模型，每个模型各跑指定轮数。上述命令共训练 4 × 32 × 100 局。

## 2. 读观测、调用网络、送回动作

一个决策步的顺序如下。

```text
Sim.reset → 双方观测
      ↓
按阵营分割 → 屏蔽不可用信息 → 网络前向 → 选离散动作
      ↓                                          ↑
Sim.step(A, B) → 8 个物理帧 → 新观测、奖励、终局 ──┘
      ↓ 全部对局结束
Sim.stats → 汇总数据 → 更新策略或开始下一批
```

下面的采样示例可以保存为仓库根目录下的 `rollout_example.py`。它只做推理和采样，不更新参数。两边共享同一套权重，也可分别换成自己的模型。

```python
from pathlib import Path
from types import SimpleNamespace
from train import Sim, Net, OBS, PRIV, ACTIONS, np, softmax, draw

base = Path(__file__).resolve().parent
args = SimpleNamespace(
    game='D:/SteamLibrary/steamapps/common/Barotrauma',
    map=Path.home() / 'Downloads' / 'AAF-PFO-NavLab (2).zip',
)
net = Net.load(base / 'results/run11/mask.npz')
rng = np.random.default_rng(42)
n = 8
sim = Sim(args, 'aaf')
try:
    state = sim.reset(n, seed=21000, screens=True, rails=False, fault=-1)
    samples = []
    while True:
        active = state[:, 129] == 0
        x = state[:, :2*OBS].reshape(n, 2, OBS).copy()
        x[:, :, -PRIV:] = 0
        logits, value, _ = net.predict(x.reshape(2*n, OBS))
        prob = softmax(logits)
        action = draw(prob, rng.random(2*n)).reshape(n, 2)
        assert action.min() >= 0 and action.max() < ACTIONS
        next_state = sim.step(action[:, 0], action[:, 1])
        reward_a = next_state[:, 128]
        done = next_state[:, 129] == 1
        chosen = prob[np.arange(2*n), action.ravel()].reshape(n, 2)
        samples.append((x, action, chosen, value.reshape(n, 2),
                        np.stack([reward_a, -reward_a], axis=1), done, active))
        state = next_state
        if done.all():
            break
    info = sim.stats()
    print('steps', len(samples), 'plans', info['plans'], 'queries', info['queries'])
finally:
    sim.close()
```

`Sim` 的协议是同步的。每次 `reset` 后要完成整批，再取一次 `stats()`。同一批内某一行结束后仍传两侧的合法占位动作，仿真器会跳过该行。训练只使用动作前 `active` 为真的样本，包括刚刚到达终局的最后一步。若自定义循环中途放弃整批，终止该子进程并新建 Sim，避免协议错位。

### 批量传输格式

[train.py](../train.py) 包装了 [Program.cs](../Program.cs) 的二进制接口。直接使用 Python 包装器时无需自己拼字节。自行实现其他语言客户端时，使用小端 int32 与 float32，无换行符，除批末统计外不带长度前缀。

| 操作 | 输入 | 输出 |
| --- | --- | --- |
| 初始化一批 | 四个 int32，依次为 N、seed、flags、fault | `float32[N,132]` 初始状态 |
| 决策步 | `int32[N,2]`，每行依次为 A 与 B 的动作 | `float32[N,132]` 结算后的状态 |
| 结束整批 | 不再写入 | 4 字节 JSON 长度，随后读取对应字节数的 UTF-8 JSON |
| 退出进程 | 在下一批开始前写一个 int32 零 | 进程结束 |

flags 的最低三位依次表示前景、实体梯子、首局逐帧记录。`fault=-1` 关闭故障，传 414 或 417 可在第 6 步尝试锁门，第 22 步尝试解除锁定。这里使用物品 ID。实时界面的门控协议使用数组下标，两者不要混用。

## 3. 观测编码

`state` 每一行代表一局。第 0–63 列为 A 队视角，64–127 为 B 队视角，128 为 A 队本步奖励，129 为结束标志，130 为 A 队最终胜负值（−1、0、1），131 为结束时步数。尚未结束时后两列为零。B 队的奖励和胜负取反。仿真器返回的 NumPy 数组来自只读缓冲区，修改前要复制。

下面的下标均为单侧 64 维向量的零基下标。A 侧横向符号为 +1，B 侧为 −1。观测已镜像到本队视角，模型不需要再次左右翻转。详见 [Match.Observe](../World.cs)。

| 下标 | 特征和顺序 |
| --- | --- |
| 0–6、7–13、14–20、21–27 | 当前受决策角色、队友、对侧 1、对侧 2。每段依次为 `符号 × X / 2000`、`(Y − 750) / 128`、`HP / 10`、`符号 × ΔX / 170`、`ΔY / 80`、低姿指令、爬梯状态。位移取上一个团队决策间隔 |
| 28–30 | 当前角色上次导航目标的相对列（−1、0、1）、层（−1、1）、有效标志。无目标时三项为零 |
| 31–36 | 占点层、己方分差 / 10、剩余步数 / 48、当前角色在队内的编号 0 或 1、距换点步数 / 30（最小为零）、上次优先对象编号 |
| 37–39、40–42 | 分别对应对侧 1、2，每段为参考线通畅、我方看到的对侧比例、对侧看到的我方比例。对方离场时全零 |
| 43–48、49–52 | 六扇门、四个舱盖，按本队视角排列。锁定 −1，关闭或开启中 0，已开 1。B 队分别反转这两段 |
| 53、54 | 梯子是否实体遮挡、是否启用前景 |
| 55–57、58–60、61–63 | 队友、对侧 1、对侧 2 的目的地三元组，与 28–30 格式相同 |

普通模型与两个学生将 `x[...,55:64]` 置零，价值头也使用屏蔽后的输入。原始状态仍带有这些列，换网络时要在采样、梯度更新、评测和部署四处保持一致。其他角色的当前位置仍然可见，不能把该消融解释为完整的局部视野。

## 4. 输出如何驱动角色

[network.py](../network.py) 中的共享网络为 `64 → 48 → 48 → 25`。两个隐层使用 tanh。前 24 项是策略 logits，最后一项是标量价值。训练对 logits 做 softmax 后按概率采样。只需确定性展示时可取前 24 项的 argmax。**不能把价值头当作第 25 个动作**。

每个团队每 0.5 秒输出一个整数 `a ∈ [0,23]`。两人都在场时当前角色由第 34 列给出，未轮到的队友继续原命令。若有成员离场，剩余成员连续决策。

```python
goal = (a % 12) // 2
focus = a % 2
low = a >= 12
a = int(low) * 12 + goal * 2 + focus
```

目标 0–5 依次为下左、下中、下右、上左、上中、上右，均按本队视角。动作 21 表示低姿、上中、优先对象 1。B 侧的目标列由 `Match.Prepare` 镜像一次。手动控制面板使用单独的 0–11 改派编号，与上述 24 动作编码不同。

`Match.Prepare` 把动作解码到团队订单。AAF 在第一帧采集、下一帧发布计划，成员通过 `ApplyAction` 收到订单。目标或通道状态改变时，`SimPawn.OnSimulationStep` 查询 PFO，随后沿节点移动。八帧完成后 `Resolve` 同步结算。网络只负责选择离散意图，无需输出下一帧坐标或路径节点。

## 5. 从轨迹更新参数

1. 保存当前输入、动作、所选动作的旧概率、价值估计、奖励、终局标志与有效行掩码。奖励取自执行后返回的状态。
2. 当前奖励按团队差值计算。每点 HP 变化 0.025、每名角色离场 0.18、独占区域每步 0.04、终局胜负 ±1。平局终局项为 0。每局最长 48 步。
3. 从后往前计算 GAE，折扣 0.99、λ 为 0.95，终局不自举。过滤填充步并标准化优势。若换成固定长度的非终局片段，末步需要用下一状态估值自举。
4. PPO 采用概率比裁剪 0.8–1.2、熵系数 0.016、3 轮更新，每轮 4 个小批次。更新后重新采样。网络结构或后端不同可替换 `Net.predict`、`lossgrad` 和优化器，保持输入输出语义一致。
5. 蒸馏时先冻结教师，再让学生用自己的动作采样。用同一批状态分别计算教师和学生分布，软标签温度 1.5。特权教师读完整输入，普通教师和学生读屏蔽输入。

| 文件或评测名 | 用途 |
| --- | --- |
| `mask.npz` | 从头屏蔽其他目的地的 PPO，游戏样例默认权重 |
| `full.npz` | 保留其他目的地的教师 |
| `kd_full.npz`、`kd_public.npz` | 特权教师和普通教师分别蒸馏出的学生 |
| `init`、`drop` | 未训练基线与评测时临时屏蔽的 full，无额外权重 |
| `config.json`、同名模型日志、`eval.json`、`replays.json` | 训练参数、逐轮统计、换边评测、首局回放 |

`.npz` 保存六个数组，依次为各层的权重和偏置。形状为 `[64,48]`、`[48]`、`[48,48]`、`[48]`、`[48,25]`、`[25]`。用 `x @ W + b`，行主序，float32。没有优化器状态，重新加载只能从这些参数继续，无法精确恢复中断时的优化器和随机流。

比较模型时使用相同开局、对手和换边安排。平均得分按胜 1、平 0.5、负 0 计算，与胜率、累计奖励分开记录。每个训练种子独立保存。单一种子的结果只适合确认流程。自定义模型若改变输入宽度、门序或动作含义，需同步修改 C# 协议、Python 解码、实时桥接和游戏端编码。

## 部署到游戏内的 AAF 样例

[NavSimAI](../NavSimAI/) 是源码样例，随项目提供一份离线训练的屏蔽模型。**本次没有编译、安装或实机测试游戏插件。** 它负责两队各两位 Bot 的走位与占点，游戏内由 AAF 接管导航。不会替换游戏的伤害、装备、阵营或胜负规则。

### 构建与安装

以下是使用者后续的构建步骤。无需启动训练器。默认使用 [Model/mask.npz](../NavSimAI/Model/mask.npz)，也可在编译时传入同结构学生的绝对路径。

```powershell
.\NavSimAI\Build.ps1
# 或选择自训权重
.\NavSimAI\Build.ps1 -Model (Resolve-Path .\results\run11\kd_full.npz).Path
```

脚本把 Windows Client 与 Server 插件生成到 `NavSimAI/bin/Windows/`，权重编译进各自的程序集。将 `NavSimAI` 下的 `filelist.xml`、`PluginInfo.xml` 和 `bin` 按原结构放在游戏的 `LocalMods/NavSimAI/`。联机各端使用相同的构建。启用顺序为 PathFinding Overhaul（可选）、AdvancedAIFramework 1.1.1、NavSimAI。示例编译引用 Barotrauma 1.15.38.1，未带上游运行时 DLL。PFO 交给 AAF 兼容模块选择。未启用或没有注册时，AAF 可以使用默认导航服务。

### 发起与释放

在单机或服务器本地控制台运行。多人客户端不发起绑定。先在原 NavLab 双层实验区放置四个可用的人类 AI，保证他们在同一艘静止的船内。示例按参数顺序分出两队，与游戏内阵营设置独立。

```text
navsim_bots
navsim_start 12 13 14 15
navsim_status
aaf_list
navsim_stop
```

用第一条命令实际列出的四个实体 ID 替换示例数字。前两位是 A1、A2，后两位是 B1、B2。没有自动选择玩家或强行抢占已有绑定。手工停止、换轮、角色失效或模型适用区域失效时释放控制。状态命令显示当前导航服务、决策数、各角色的指令与执行反馈。只有实际到达时，AAF 的 `Progress.Arrived` 才会成立。

### 部署差异

| 环节 | 游戏样例 |
| --- | --- |
| 读观测 | 主线程按 NavLab 的十个通道的相对位置建立局部坐标，读取实际角色、门状态和姿态。落地角色的 Y 对齐该层路点，导航目标按角色站立碰撞体中心高度转回世界坐标。HP 用当前活力占比近似，前景和实体梯子关闭 |
| 决策 | 每队一组，按已提交的决策轮换角色。工作线程只处理不可变观测和嵌入的模型，屏蔽最后九项，选最高概率动作 |
| 执行 | `CharacterAgent` 接收 `Motion.Navigate` 和世界坐标 `NavigationGoal`。AAF 处理寻路、爬梯、开门和重算。低姿仅在到点后尝试维持，途中姿态交给路线执行器 |
| 对局 | 24 秒循环，12 秒换点，内部统计占点。优先对象位作为策略历史保留，不发送攻击或使用物品输入。不会触发游戏任务结算 |
| 复用范围 | 适配已知的 NavLab 区域。真实角色控制、原版行走、交互时序、活力和离线近似存在差异。离线得分不能当成游戏内表现 |

若更换网络，先对照 [Policy.cs](../NavSimAI/Policy.cs) 的权重布局，再修改 [Arena.cs](../NavSimAI/Arena.cs) 的地图与特征编码和 [Team.cs](../NavSimAI/Team.cs) 的动作转换。游戏端只依赖 AAF 的公开接口，不在插件里启动训练进程或另行驱动 AAF 时钟。
