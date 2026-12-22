# spirula-studio でキャプチャを作る

[spirula-studio](https://github.com/harry7557558/spirula-studio) は、映像や写真から 3DGS を作る単一の実行ファイル。
フレームの抽出、AI マスク（SAM 3）、SfM、学習まで入っていて、Python も COLMAP も要らない。
Vulkan で動く。R6（Avata 2）、R5 の 360（Insta360 X3）、FDF CUP 2026 R6（iPhone の RTK ＋ DJI）、屋内の THETA V、
屋内スキー場の Insta360 X5 を通した。**R6、FDF、THETA V、X5 の動画は採用、R5 の 360 は不採用。**

## 置き場所

win4090 に 3 つある。C: は 98% 埋まっているので、どれも D:（作業場も `D:\JDL-2026-R6-spirula\` など D:）。

| exe | 中身 |
|---|---|
| `D:\spirula-2026.9.30\spirula.exe` | 本家 2026.9.30（Windows Vulkan 版の zip） |
| `D:\spirula-src\build_vulkan\spirula.exe` | RTK の拘束を足した fork（9.30 が土台、下の「RTK を SfM の中で効かせる」） |
| `D:\spirula\spirula.exe` | 本家 2026.9.20。R6・R5 はこれで作った |

- **scp の宛先は `win4090:D:/...` と書く。** `/d/...` は scp が解釈せず、`remote mkdir ... No such file` で失敗する
- 学習は数十分かかるので、SSH が切れても死なないようにスケジュールタスクで回す（win4090 の罠は
  memory の `win4090-windows-box`）
- **`train` は既定で `--keep-viewer-alive 1`。** 学習が終わってもビューアのプロセスが残り、GPU を握り続ける。
  `--keep-viewer-alive 0` を付ける
- CLI の SAM 3 のモデルは自分で置く：`https://huggingface.co/PABannier/sam3.cpp/resolve/main/sam3-q4_0.ggml`
  （707 MB、Meta の SAM 3 ライセンス）。GUI は同意の画面を出して `%APPDATA%\spirula-studio\models` に落とす

## R6：DJI Avata 2 の映像（採用）

```bash
# 抽出。動きに合わせて間隔を変える（平均 3 fps 相当）。967 枚を 1.7 分（GPU デコード 680 fps）
spirula sam extract DJI_..._0016_D.MP4 -o images/v16 --skip 20 --adaptive

# SfM。GPS の位置で実スケールと向きを決める
spirula sfm auto images -o ws --data-type video --camera-mode single --focal 1048 \
  --metric-positions positions.txt --prefilter-sequential --audit

# 学習
spirula train --data . --colmap-recon-dir ws/sparse/0 --cap-max 3000000 --num-iterations 30000 \
  --sh-degree 3 --background-mode sh --floater-suppression mild --distraction-robustness mild \
  --keep-viewer-alive 0
```

- **Avata 2 のテレメトリは spirula が読めない**（`--telemetry` は `Telemetry: cannot read ... -- -`）。
  spirula の `djmd` の読み取りは Osmo 360 の protobuf 用。代わりに `--metric-positions` に
  `image_name X Y Z`（メートル、ENU）の 1 行 1 枚のファイルを渡す。exiftool で抜いた GPS から作った
  （win4090 の `D:\JDL-2026-R6-spirula\tools\metric_positions.py`。原点は R6 の GPS フィットと同じ
  lat0/lon0、高度は `RelativeAltitude`、時刻は `フレーム番号 / 59.94 + 0.033 s`）
- 結果：949/967 枚が登録、再投影 0.47 px、GPS との差は RMS 0.63 m、上向きの誤差 1.0°。
  SfM 2 分 35 秒（同じ素材で COLMAP は 40 分）、学習 23 分 40 秒、PSNR 34.2
- **同じ印刷のアーチへの貼り間違いを `fold-split` が切った。** COLMAP は、ゲート付近の 26 枚を別のアーチに
  貼っていた。spirula はそれを「2 つの場所が重ねて書かれている」と検出して、17 枚（97.7〜101.6 秒）を別モデルに
  切り離した。貼り間違いは起きない代わりに、その 4 秒はメインのモデルに入らない
- 出力の PLY は SfM の ENU メートル座標のまま（`scene_transform.json` が恒等）。Unity へは
  `fit_transform.py --apply` に `{"scale": 1, "R": [[1,0,0],[0,0,1],[0,1,0]], "t": [0,0,0]}`
  （y と z の入れ替え、det −1）、web へは R を `[[1,0,0],[0,0,1],[0,-1,0]]` にしたもの
- **不透明度が柔らかい。** 中央値 0.11（AirVis の MCMC は 0.98）、5 m を超える splat は 1,870 個（AirVis は 43,843 個）。
  Saqoosha が `w` で比べた判定は「浮遊物が少ない、色が悪い」。色は AirVis 版に Saqoosha が SuperSplat で掛けた
  編集を splat ごとに復元して掛けた（`tools/recolor_r6_edit.py`）
- 地面は AirVis 版より 0.2 m 低い（最も密な層が y 0.9 対 1.1）。placement の位置と turn は同じ値で合う

## FDF CUP 2026 R6：iPhone（RTK）＋ DJI

iPhone Air の歩き撮りに rtk-clapper で全フレームの RTK を付け、DJI の空撮と混ぜた。SfM は RTK を中で効かせる
fork（下の「RTK を SfM の中で効かせる」）。
作業場は `D:\FDF-2026-R6b-spirula\`（採用した撮り直し）と `D:\FDF-2026-R6-spirula\`（朝の 1 回目）。

```bash
# iPhone：PPK の位置を全フレームに（rtk-clapper。4K で約 20 分、ほぼ ffprobe）
tools/geotag.py IMG_5440.MOV local/sdlog/<log>.csv --pos local/ppk/<log>.pos --out <dir>
tools/sfm/metric_positions.py <dir>/IMG_5440.frames.csv names.txt pos_ppk.txt enu_ppk.csv  # names は ip40/00001.jpg の形

# 抽出。動画ごとにサブフォルダ（カメラがフォルダ単位で分かれる）
spirula sam extract video/IMG_5440.MOV -o x/ip40/images --skip 15 --adaptive \
  --model D:/spirula/models/sam3-q4_0.ggml --text "person; backpack" --mask-mode image   # マスクは x/ip40/masks
# → images/ip40 と masks/ip40 に移す。DJI の写真は 3840 幅に縮めて images/dji に置く（sips -Z 3840、EXIF は残る）

spirula sfm auto images -o ws1 --data-type video --camera-mode folder \
  --metric-positions pos_ppk.txt --metric-min-perp 0.02 --position-gate 2 --position-sigma 0.01 \
  --prefilter-sequential --audit
```

- **`--camera-mode folder` で iPhone と DJI を別カメラにする。** 焦点距離は EXIF から入り、動画の DJI はエピポーラの
  投票で決まった（4608 → 2,506 px）。学習はマスクを `masks/<サブフォルダ>/<stem>.png` で見つける（`find_aux_file`）
- **位置は PPK の FIX だけ渡す。** 基準局が途切れた後のライブ FIX と PPK の FIX は使わない（朝の IMG_5437 は動画の開始前に
  基準局のデータが切れていて、位置なしで入れた。それでも映像だけで 149/152 枚登録した）
- **DJI の写真にはマスクを掛けていない。** `sam extract` は動画しか受けない。人は少なく小さいので学習に任せた

| | 朝（IMG_5436/5437 ＋ DJI 動画 2 本） | 撮り直し（IMG_5440 ＋ DJI 写真 286 枚） |
|---|---|---|
| 登録 | 1,832/1,862、モデル 3 個（主 1,832） | 992/999、モデル 1 個 |
| FIX との差 | 202 台、RMS 6.5 cm | 629 台、RMS 6.6 cm（9.30 の fork で 6.9 cm） |
| iPhone の高さ（地面から、中央値） | 1.41 m | 0.87 m |
| 学習（3M / 30k、random 背景） | 41 分 | 21 分 |

### 目の高さに水平の板が出る

**歩き撮りでカメラが全部同じ高さにあると、その高さに大きく平たい水平の splat が出る。** 水平の板はどのカメラからも
真横に見えて線になり、画像にほとんど写らないので、損失が罰しない。朝の版では地面から 1.2〜1.6 m（カメラの高さ 1.41 m）に
面積×不透明度がほかの高さの 3〜10 倍集まっていて、Saqoosha が SuperSplat で見つけた地点も 1.44 m だった。
DJI が 3〜5 m の低空から浅い角度で見ていても消えなかった。

**直したのは撮り方。** iPhone を膝の高さ（0.5 m 前後）で 20〜30° 下に向けてレースラインを歩き、DJI は低空の写真を足した。
1.0〜1.9 m の帯の板は 736 個 → 34 個（面積×不透明度 173 → 7）。後処理で抜く手（地面から 1.0〜1.9 m・法線が鉛直から 18° 以内・
平たいものを削除、朝の版で 4,234 個）もあるが、地面が近くから撮られていないぼやけ（ドローン目線の 0.5 m で見える）は直らない。

測り方：2 m 四方ごとに「小さく不透明な splat が最も密な 10 cm の層」を地面とし、そこからの高さで数える。平たい水平の条件は
「2 番目の軸 > 0.3 m、最短軸 < その 5%、最短軸（法線）が鉛直から 14° 以内、不透明度 > 0.1」。斜面では絶対高さで数えると
山が消えるので、必ず地面からの高さで見る。

## RTK を SfM の中で効かせる（fork）

素の spirula は位置ファイルを最後の相似変換にしか使わない。歩き撮りでは、似た場所に逐次登録で貼られた区間が 100 m 先に飛び、
残りも 0.1〜2 m 曲がった。fork が足すフラグは 3 つ：

- `--position-gate M`：当てはめた位置から M m 以上離れる登録と統合を拒む。R6b では 11〜19 m 飛んだ 2 枚を拒んだ
- `--position-sigma S`：全体の BA で、各カメラを自分の位置へ S m の標準偏差で引く。実装は 9.30 本家の姿勢事前分布
  （`PosePriors` / `PriorCentre`、GPS テレメトリ用の仕組み）に位置ファイルを渡す `PositionPriors`（`src/sfm/map/PositionPriors.h`）。
  dense と CG のどちらのソルバーでも効くので `--ba-solver` は要らない。外れは当てはめの内側半径で落としてあるので、Huber は切ってある。
  `--telemetry` との併用は拒む（事前分布の口が 1 つしか無い）
- `--metric-min-perp F`：細長い経路の当てはめを「一直線」として拒む閾値（既定 0.05）。往復 220 m の歩き撮りは 4.5% しか横に広がらず、
  既定のままだと拘束もメートル座標も黙って止まる。0.02 で通る

gate 2 / σ 1 cm で FIX との差 5〜10 cm。σ 5 cm では押し切れなかった。

**ソースは `~/repos/OSS/spirula-studio-rtk930`（枝 `rtk-position-prior-930`、GitHub には上げていない）。** win4090 の `D:\spirula-src` は
同じ枝で、ビルドは `D:\spirula-src\vdgs-build.bat` をスケジュールタスクで回す。`cmd` 経由だと PATH が 8191 文字を超えて
`findstr` から死ぬので、このバッチが短い PATH を組む。Vulkan SDK は `C:\VulkanSDK\1.4.357.0`。
9.20 土台の旧 fork の exe は `D:\spirula\spirula-fork-6b70e20.exe` に残してある。

## 速さと学習の長さ（2026.9.30、R6b 999 枚）

| 工程 | 9.20 の fork・4090 | 9.30 本家・4090 | 9.30 本家・M1 Max |
|---|---|---|---|
| 抽出＋SAM マスク（713 枚） | 4 分（SAM 3） | 未計測（既定が SAM 2.1 になり 2〜3 倍速いとされる） | — |
| SfM | 6 分 20 秒 | 2 分 10 秒（復元 5:22 → 1:16） | 63 分（ペア選択の採点だけで 47 分半） |
| 学習 30k / 3M | 21 分 16 秒 | 21 分 19 秒 | ETA 8 時間 45 分以上（止めた） |

**9.30 で速くなったのは SfM だけ。** 本家のままだと RTK の拘束が無く、FIX との差が 9.7 cm になる。9.30 の fork は 6.9 cm・3 分 20 秒
（学習と GPU を分け合った状態での計測）。**Mac は使えない。**

**学習を削ると、ghostline のリアルタイム追跡が悪くなる。** 地図の元にするスキャンだけを差し替えて、同じ d05 で測った
（地図は d05 を除いた 5 本の飛行と scan cameras から作った。win4090 の `C:\Users\saqoosha\VDGS\dvr\rt\scanab\`）：

| 学習 | 時間 | 描く点 p50 / p90 | 1 m 以内 | 軌跡 p50 / p90 |
|---|---|---|---|---|
| 7k / 1M | 4 分 | 0.77 / 2.04 m | 64% | 0.43 / 1.01 m |
| 15k / 3M | 11 分 | 0.61 / 1.79 m | 75% | 0.30 / 0.78 m |
| 30k / 3M | 21 分 | 0.54 / 1.39 m | 81% | 0.27 / 0.68 m |
| 60k / 3M | 49 分 | 0.53 / 1.25 m | 85% | 0.26 / 0.60 m |
| 30k / 5M | 24 分 | 0.54 / 1.36 m | 82% | 0.26 / 0.63 m |

- 30k が基準。60k の改善は、同じ 30k を 2 回測った揺れ（p90 1.39 と 1.33）と同じくらいの大きさ。前日に撮れて時間があるときだけ 60k にする。
  splat を 5M に増やしても効かない
- スキャンの色を DVR に合わせても（`dvr2`）追跡は変わらない（0.55 / 1.39 m）。追跡の照合（XFeat）は入口でグレーにしている
- ENU の出力を web 座標に直すのは `fit_transform.py --apply enu_to_web.json`（win4090 の `D:\FDF-2026-R6b-spirula\enu_to_web.json`）。
  学習の出力は `outputs/<name>/step-*.ckpt/splat.ply`

## R5：Insta360 X3 の 360（不採用）

```bash
# X3 はレンズごとに別ファイル。同じフレーム番号で機械的に抜く（--keep 0）
spirula sam extract VID_..._00_007.insv -o images/cam0 --skip 30 --keep 0
spirula sam extract VID_..._10_007.insv -o images/cam1 --skip 30 --keep 0

# 2 本を 1 つのリグに束ねる。X3 のテレメトリ（IMU 1000 Hz、GPS 無し）は読める
spirula sfm auto images -o ws --data-type video --rig dual-fisheye=cam0,cam1 \
  --camera-model opencv-fisheye --masks masks_person --telemetry VID_..._00_007.insv --audit

spirula train 360-camera --data . --colmap-recon-dir ws/sparse/0 --mask-dir masks_person ...
```

- **`--keep` で鮮鋭なフレームを選ばせてはいけない。** 2 本が別々の瞬間を選び、リグの対にならない
- マスクは 3 層：`sam mask --shape "ellipse 0.5,0.5,0.49,0.49; -rect 0.33,0.9,0.67,1"`（縁とマウント。
  自動検出の縁は半径 0.54 と緩い）に、`sam track --text person` を重ねる
- **`sam track` は `frame_00000.png` の連番で書く**（stem ではない）。そのままだと `sam mask` の交差も
  SfM のマスクの照合も、黙って外れる。読んだ順の stem に付け替えてから重ねる
- 結果：548/568 登録、モデルは 1 つ、スケールは IMU から（不確かさ 1.75%）。リグの基線 3.7 cm は
  X3 のレンズ間隔と一致する。学習 27 分 38 秒、PSNR 27.8
- **不採用の理由**：面積 × 不透明度の 99.8% が、60 m より外の空のドームだった。外接球で視点を決める
  ビューアでは地面が見えない。ドームを切っても採用に至らなかった。trainer を替えても、360 単独では
  使い物にならないという前の結論（gsplat）と同じ

## THETA V の屋内（採用）

オフィスのワンフロアを RICOH THETA V で撮った。**静止画 25 枚は穴だらけで不採用、動画 5 分は図面と壁が重なるところまで行った。**
作業場は win4090 の `D:\office-floor-video\`、道具は同じ場所の `tools\`（`split_dual.py` `level_sfm.py` `fit_plan.py`）。

- **THETA V の 4K 動画は正距円筒ではなく dual-fisheye**（3840×1920 に 1920² の円が左右に 2 つ。静止画はカメラ内でつないで
  あるが動画はつながない）。正距円筒として SfM に渡すと通らない。抽出したフレームとマスクを左右に切って `images/cam0` `cam1`
  にし（`split_dual.py`、魚眼の円の外は半径 0.48 でマスク）、R5 と同じリグで束ねる
- 静止画は正距円筒なので `--camera-model equirectangular --camera-mode single` で通る（25/25、1.79 px）。量が足りないだけ

```bash
spirula sam extract R0010131.MP4 -o images --skip 8 --adaptive \
  --model sam3-q4_0.ggml --text "person; leg; shoe" --mask-mode image   # 5 分 → 1071 枚、7 分半
python split_dual.py .                                                  # WSL の ~/r6venv で
spirula sfm auto images -o ws --data-type video --rig dual-fisheye=cam0,cam1 \
  --camera-model opencv-fisheye --masks masks --audit                   # 2142/2142、0.64 px、6 分
spirula train 360-camera --data . --colmap-recon-dir ws/sparse/0 --mask-dir masks \
  --cap-max 3000000 --num-iterations 30000 --sh-degree 3 --keep-viewer-alive 0   # 37 分
```

- `--text person` だけだと上半身しか取れず脚が残る。`"person; leg; shoe"` にした
- SfM の座標は向きも縮尺も任意（`gauge.txt` が `oriented 0` `metric 0`）。`up cameras+exif` で水平を取るが、THETA の生の魚眼は
  90° 寝ているので当てにならない

### 床を水平にして図面に合わせる

`level_sfm.py SPARSE PLY OUT.json OUT.png` → `fit_plan.py SPARSE LEVEL.json PLAN.pdf OUT.json OUT.png '<init>'` →
`tools/fit_transform.py --apply`（SH も回る）。出力は図面の実寸メートル、原点は室内の壁の角の床、上は −Y（**SuperSplat は PLY を Z 軸まわりに 180° 回して読む**ので、PLY の中は Y 下向きにすると正立する）。

- **上下の軸** = 平たい splat の法線を 3 方向にまとめ、その中で平面の量が最多の軸（床・机・天井が全部水平なので壁より多い）。
  カメラ経路が最も薄い軸と一致するかを確かめに使う。持ち歩いたワンフロアの動画では一致した（広がり比 0.43）が、その場で
  振っただけの 66 秒の動画ではカメラ経路は決め手にならなかった（0.77）
- **床の判定は 3 回まちがえた。** 「点が多い端」「暗い色」「両端のうち密なほう」はどれも、机の天板の層か、下がり天井の層に
  だまされた。0.5〜99.5 パーセンタイルで端を取ると遠くのノイズで窓が外れる。効いたのは「2〜98 パーセンタイルで端を決め、
  カメラより下で最初の強い層（最大の 30% 以上）」。**決める前に、その層の点を 1 フレームに描いて床に乗るのを見る**
  （`obscheck.py`、images.bin の観測から引く）
- **図面合わせのスケールを自由に探させると、点群を縮めて 1 本の壁に貼り付く**（片側だけの距離なので）。3.7 m/単位、1.55 m/単位の
  偽解が出た。上面図（`topview.py`）で壁の角と窓側の向きを読み、`{"corner":[x,z],"window_dir":[dx,dz],"scale":s}` を初期値に
  渡す。窓側の壁は点が途切れ途切れ（窓）、コアの壁は連続、で見分けた
- 2D の負のスケールは半回転と同じだが、3D に組むと上下まで裏返る。s > 0 に直して角度に π を足す
- 結果：6.196 m/単位。高さは床 0 で、机の天板と天井の層がそれぞれ実物らしい高さに出た。2,975,732 splats

## Insta360 X5 の 360 動画を複数本（採用）

屋内スキー場を 6 本（計 14 分）。rt4090 の Linux 版（2026.10.6）。

- **X5 の `.insv` は 1 ファイルに 2 レンズのトラック**（X3 はレンズごとに別ファイル）。`--sync` で同じ瞬間をそろえて抜けるが、**`--sync` だと抜きながらマスクできない**（`masking during extraction does not support synchronized tracks`）。後から `sam track` だと混んだ場面で 1 枚 6 秒かかる。`--track 0` / `--track 1` を別々に `--keep 0` と同じ `--skip` で抜けば、フレーム番号がそろってリグの対になり、`--model --text … --mask-mode image` も同時に使える（1 枚 0.45 秒）
- **動画が複数あるとき、テレメトリは manifest の `captures:` で動画ごとに渡す**。キーは `prefix:`（単数）で、値はコマのフォルダ名そのもの（`prefix: v212`）。`prefixes:` は黙って無視されて prefix が空になり、全部のコマが最初の動画の IMU に結び付く。`prefix: v212/` と末尾に `/` を付けると、どのコマにも一致しない（`sensors not used -- no registered image has a sensor time`）。リグの `members` は末尾の `/` を取るが、`captures` は取らない（`src/sfm/core/Manifest.cpp`）
- **テレメトリが効かなかった動画は、ブロックごと別の位置に置かれて二重化する**。ログの `IMU-to-lens rotation from N frames` が全部のカメラに出ているかを確かめる。効いていても外れる区間はあるので、動画どうしの点の共有とコマ順の位置の飛びも見る
- 結果: 6 本で 4,070 枚が 1 モデル、0.53 px、縮尺と水平は IMU から。600 万 splats で学習 3 時間 36 分
