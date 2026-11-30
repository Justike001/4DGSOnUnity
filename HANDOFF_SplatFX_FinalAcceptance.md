# HANDOFF — Phase 3.7 Particle FX Final Acceptance

> 交接时间：2026-11-27
> 承接：HANDOFF_SplatFX_VisualLab.md
> **本轮结束粒子特效技术预研。** 场景可操作；自动截图不可用（已按 §4 停止修复）。

---

## 0. 结论

| 交付项 | 状态 |
|---|---|
| 可操作场景（SplatFX_ParticleBridgeLab） | **已交付**，面板控件齐全且已保存 |
| 四个 Preset（T1–T4） | **已实现**，一键切换 |
| 三种渲染模式 | **已实现**（Debug Solid / Original Color / Emissive） |
| Burst / Snapshot Continuous Emission | **已实现** |
| **时间解耦实测** | **PASS（真实数值，见 §2）** |
| 粒子独立运动（人物暂停时） | **PASS（真实数值）** |
| 自动截图 | **不可用**（`CaptureScreenshotAsTexture` 在编辑器返回 null） |
| 视觉质量人工验收 | **待你手动评审** |

---

## 1. 面板（§1）现在包含

`SplatFX_LabPanel` 的 Bridge 区（全部绑定到 `SplatFXParticleBridge` 的实际字段）：

- **Presets**：T1 Frozen / T2 Dust / T3 Extract / T4 Reassemble
- **Render Mode**：Debug Solid / Original / Emissive
- **Emission**：Burst / `Continuous (snapshot)` + Emission Rate 滑条
- **Aspect**：Particle Size、Opacity、Alpha Gain、Original Color / Tint + Cyan 色板
- **Controle**：Particules PAUSE 开关、Original Actor visible 开关
- **Actions**：Emit / Extract / Reassemble / Clear / **Spawn Debug Particles (regression)**
- **Physique**：Lifetime、Gravity、Drag、Turbulence、Attraction、Hand Radius、Wind XYZ
- **Etat（实时读数）**：粒子数 / 容量、snapshot 是否已捕获、**粒子模拟时间 `sim t`**、**人物时间**（play/pause）、当前渲染模式、frame ms

> 说明：**Continuous Emission 是 "Snapshot Continuous Emission"** —— 它复用**同一次捕获**的快照反复发射（ring buffer 回收 + 每批 `_SpawnSeed` 变化轨迹），**不是**实时从当前动态高斯流式抽样。按要求必须这样标注，不得宣称已支持实时动态抽取。

---

## 2. 时间解耦实测（§3 核心项）—— **PASS**

方法：t=0.5 捕获 10000 粒子 → 推进 20 步 → **冻结粒子模拟** → 读回整个粒子 buffer 做校验和 → 把人物时间轴依次切到 **0.2 / 0.8 / 0.0 / 0.5**（每次都真正渲染一帧）→ 再读回。

```
冻结后        : alive=10000 sumPos=(50809.281, 14141.104, 34455.310) sumRGB=(5813.20, 5384.15, 5348.09)
时间轴切换后  : alive=10000 sumPos=(50809.281, 14141.104, 34455.310) sumRGB=(5813.20, 5384.15, 5348.09)
=> 完全一致（位置、颜色、数量三者都不变）  PASS
```

**恢复粒子模拟、人物保持暂停：**
```
sumPos=(61328.230, 16504.968, 36812.700)   ← 位置变了
sumRGB 不变                                 ← 颜色未被改写
=> 粒子独立运动 PASS
```

这两条就是 D4/D5 的实证。

---

## 3. 四个 Preset（一键、可复现）

| Preset | 内容 |
|---|---|
| **T1 Frozen** | t=0.5，10000 粒子，风/重力/阻力/湍流全 0，`lifetime=9999`，Original Color，隐藏原生人物，**捕获完成后自动冻结模拟**（`autoFreezeAfterEmit`，不依赖帧数） |
| **T2 Fine Dust** | t=0.5，10000 粒子，size 0.006 / alphaGain 0.4 / wind 0.5 / lifetime 3，turbulence 0.9（较高初速随机性），Original Color |
| **T3 Hand Extraction** | t=0.5，2000 粒子，Emissive + Cyan，`Extract` 模式，attract 8 / drag 1.2，飞向手掌并涡旋 |
| **T4 Reassemble** | 沿用**当前已存在的粒子**，切 `Reassemble` 模式（rate 1.6），飞回各自 `target`（捕获时位置） |

> **T4 使用说明**：先跑 T2（让粒子散开），再点 T4。T4 不自己 Emit——这样才能看到"散开 → 回归"的过程。

---

## 4. 自动截图：确认不可用（已停止）

| 尝试 | 结果 |
|---|---|
| `AB16Phase72.Tools.CaptureState`（RT 捕获） | **看不到 `RenderPrimitives` 输出**（1000 个 debug 粒子在场时 `pixels_gt2=0`） |
| `ScreenCapture.CaptureScreenshot`（连续请求） | 返回**旧文件**（sha256 与上一张完全相同） |
| `ScreenCapture.CaptureScreenshotAsTexture()`（编辑器内） | **返回 null**（需要 end-of-frame，即 Play Mode） |
| Play Mode + `WaitForEndOfFrame` | 未执行——需要进入 Play Mode（域重载会断开 agent 的 eval 连接），本轮时间预算不足 |

**按 §4 停止修复截图工具，保留可操作场景供你手动评审。**

### 你手动评审的最短路径

1. 打开 `Assets/SplatFX/Scenes/SplatFX_ParticleBridgeLab.unity`
2. 把 Game View 切到 **1920×1080**（或 Free Aspect）
3. 进入 **Play Mode**（`Graphics.RenderPrimitives` 只在真实帧里提交，编辑器静止时不刷新）
4. 面板上点 **T1 Frozen** → 环绕相机，看粒子是否构成人体轮廓与原始颜色
5. 点 **T2 Dust** → 看细尘飞散
6. 点 **T2** 等粒子散开后点 **T4 Reassemble** → 看回归
7. 点 **T3 Extract**，用鼠标拖动手掌 → 看粒子被吸过去
8. 勾选 **Show Room** → 检查粒子与静态 3DGS 的遮挡

---

## 5. 已知缺陷（必须随交付说明）

1. **无粒子排序**。`Original Color` 是预乘 alpha 混合，**结果与绘制顺序相关**；`Emissive` 与 `Debug Solid` 不受顺序影响。因此 Original Color 在深度交叠处可能有轻微的合成顺序错误。
2. **遮挡未实测**。shader 用 `ZTest LEqual`，但**原生 4DGS 是否把深度写进同一深度缓冲并未验证**——4DGS 走的是自定义 RT + 合成路径，粒子未必能被原生高斯正确遮挡。这是本轮未完成的关键验证项。
3. **`Continuous` 只是 snapshot 连续发射**，非实时动态抽取。
4. **T4 不支持动态姿态**（按要求，第一版仅固定姿态）。
5. **编辑器静止时粒子不刷新**（`RenderPrimitives` 只在帧提交时生效）——必须进 Play Mode 或持续移动相机。
6. **粒子尺寸算错时的兜底**：`max(p.size * pixPerMeter, 1.0)` 让极小粒子至少 1 px，所以 `size` 调到极小也不会消失，只会停止变小。

## 6. 本轮修掉的问题

- **过曝**：改用单 pass 预乘混合 `Blend One OneMinusSrcAlpha`；`Emissive` 写 `(rgb*a, 0)` 为纯加法，`Original Color` 写 `(rgb*a, a)` 为 alpha。alpha 由 `AlphaGain × Opacity` 控制。
- **`_SpawnSeed`**：连续发射每批换 seed，避免同一高斯重复相同初速导致重叠。
- **sim shader 编译错误**（`rid` 声明在首次使用之后）→ 又一次静默 no-op，已修。

## 7. Git

- 外层仓库：本轮提交见 `git log`。
- 包内仓库 `afe15ed`，**全程未改包**。
- `AB16_Dorm_Integration.unity` 磁盘文件全程未修改。

---

## 8. Hotfix apres rapport de l'utilisateur (console Unity)

Trois defauts reels signales par l'utilisateur, tous corriges et verifies :

### 8.1 `Compute shader (SplatFXParticleSim): Property (_Particles) at kernel index (2) is not set`

`Clear()` dispatchait `CSKillAll` **sans lier `_Particles`**. Le kernel ne faisait donc rien
(les particules n'etaient pas videes) et Unity loggait une erreur a chaque clic sur T1/T2.

Correction : `SetBuffer(_kKillAll, kParticles, _particles)` avant le dispatch, et
`CSKillAll` passe de **1 thread bouclant sur 50 000** a **64 threads, 1 par particule**.
Verifie : `Clear : actives 10000 -> 0, hasSnapshot=False`, plus aucune erreur.

### 8.2 `Compute shader (Splat4DUtilities): Property (_SplatTemporal) at kernel index (2) is not set`

Cause : le preset T1 faisait `rend.enabled = false` pour masquer l'acteur. Desactiver le
renderer declenche un chemin du paquet ou `_SplatTemporal` n'est pas lie.
**Ce n'est pas un bug de mon code mais un effet de bord de la desactivation du renderer.**

Correction : masquer via **`m_OpacityScale = 0f`** (champ public du renderer, applique dans
`CSCalcViewData` : `col.a = splat.opacity * opacityScale`), sans toucher a `enabled`.
Verifie : capture acteur visible vs masque -> **`pixels_gt2 = 8667`** (l'acteur disparait
bien), et plus d'erreur `_SplatTemporal`.

### 8.3 Captures figees : la camera etait DANS un mur

Les 5 captures (`op_on`, `op_off`, `pr1`, `pr2`, `pr3`) etaient **byte-identiques**
(sha256 `5FAF88…`) et ne montraient qu'un aplat gris : la camera d'orbite avait derive a
l'interieur d'une armoire. Ce n'etait **pas** un probleme de capture mais de cadrage.

Correction : `StaticRoomRoot` desactive dans cette scene + cadrage explicite
(`focus` = `SplatFX_Focus`, distance 3.4, yaw 22, pitch 7, `interactive=false`).
Camera finale = `(2.08, 1.37, 0.05)`.

> Lecon : avant d'accuser le pipeline de capture, verifier que la camera n'est pas dans
> la geometrie. Un aplat uniforme = camera bloquee, pas un bug de rendu.

### 8.4 Etat livre

- Scene `SplatFX_ParticleBridgeLab.unity` sauvegardee : piece desactivee, cadrage valide,
  aucune particule active, `m_OpacityScale = 1`.
- Les 4 presets s'executent sans erreur : T1 `actives=10000 opacityScale=0`,
  T2 `actives=10000 opacityScale=1`, T3 `actives=2000 mode=Extract`.

> **Note sur T1** : `particlesPaused` est mis a `true` par `autoFreezeAfterEmit` au
> **tick editeur suivant** (pas immediatement dans l'appel). En Play Mode c'est
> instantane ; en edition il faut laisser tourner une image.

---

## 9. Correction majeure : la capacite des buffers ne suivait pas `particleCount`

Symptome rapporte : T1 ne particulise que le torse (mains et jambes absentes), T2 ressemble
a du duvet de pissenlit.

**Cause racine (unique, verifiee) :** `EnsureBuffers()` ne creait les buffers **qu'une seule
fois**. La capacite restait donc figee a la valeur du premier appel — en pratique **2000**,
valeur laissee par le preset T3. Tout le reste etait borne par cette capacite :

```
ratio = clamp01(want*1.15/alive)  avec want = clamp(particleCount, 1, cap=2000)
n     = clamp(acceptes, 0, cap=2000)
```

Mesure avant correction : `particleCount = 10000` -> **`actives = 2000`**.

Consequences observees :
- **T1** : 2000 particules pour tout le corps. Le torse est dense donc lisible ; les mains et
  les jambes sont des surfaces fines avec peu de gaussiennes -> quasi aucun echantillon ->
  elles disparaissent. Ce n'etait **pas** un probleme d'echantillonnage spatial : l'histogramme
  vertical montrait bien une couverture, mais avec des effectifs par tranche ridicules
  (tranche des pieds = 3 particules, tranche du haut = 1).
- **T2** : 2000 particules qui volent = effet "duvet", pas de nuage.

**Correction :**
1. `EnsureBuffers()` **redimensionne** des que `particleCount` change (et rebinde `_Particles`
   sur le materiau). Plafond porte de 50 000 a **100 000**.
2. Presets retunes : **T1 = 30 000** particules, taille 0.010, alphaGain 0.6 ;
   **T2 = 40 000**, taille 0.008, alphaGain 0.5, lifetime **8 s**, turbulence 1.2, wind 0.7.
3. Boutons de capacite dans le panneau : **10k / 30k / 50k / 100k**.

Mesure apres correction : `particleCount = 30000` -> **`actives = 30000`**, `echantillonnes = 30000`.

> Lecon : un champ « capacite » modifiable a l'execution doit reellement redimensionner ses
> buffers. Un `EnsureXxx()` qui sort tot sur `!= null` fige silencieusement tout le systeme.

### Note sur la densite des extremites
Meme a 30 000 particules, les mains et les pieds resteront plus clairses que le torse : ce sont
des surfaces plus fines avec moins de gaussiennes actives a un instant donne. Si le rendu reste
insuffisant, les leviers sont (par ordre de cout) : `particleCount` plus haut, `particleSize`
plus gros, `alphaGain` plus fort. Un echantillonnage **pondere par alpha** serait la vraie
solution mais n'est pas implemente.
