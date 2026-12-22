/**
 * Two languages for the part of the public page that explains what to do.
 *
 * Only that part. The list above it is names, numbers and licences - a Japanese reader
 * gains nothing from "4,508,391 splats" in Japanese - so the switch moves the
 * instructions and leaves the data alone.
 *
 * No i18n library. There are a dozen strings here; a framework to hold them would be
 * larger than the thing it holds.
 */
export type Lang = 'en' | 'ja'

/**
 * The names of the app's own buttons stay in English in both languages, because the app
 * itself is in English. Translating "Install mod" here would tell a reader to look for a
 * button that does not exist under that name.
 */
export const how = {
  en: {
    label: 'how',
    // Unzip is named because the download is a zip: "download and run it" is an
    // instruction nobody can follow. So is the SmartScreen dialog, which is the first
    // thing anyone meets and shows only "Don't run" until More info is pressed - the
    // point at which most people give up.
    step1a: 'Download the companion, unzip it, and run ',
    step1b: '. Windows will warn about an unrecognised app: press ',
    step1c: ', then ',
    step1d: '.',
    // The download is a .dmg, not a zip.
    macStep1a: 'Open the .dmg, drag ',
    macStep1b: ' to ',
    macStep1c: ', then open it.',
    // What to do when the button will not press, rather than why it will not.
    step2a: 'Press ',
    step2b: '. If it is greyed out, use ',
    step2c: ' to point at your VelociDrone folder.',
    // The size is the reason to wait; how it installs is not the reader's problem.
    step3a: 'Download the scan and its track from ',
    step3b: '. A few hundred megabytes, so give it a moment.',
    // Without this last half nothing appears and nothing says why: a scan is shown on
    // the track it is bound to, so any other track is an empty sky.
    step4a: 'Press ',
    step4b: ', then pick that track by name in VelociDrone.',
    download: 'Download the companion',
    windows: 'Windows',
    macos: 'macOS',
    // The one requirement a reader can fail without noticing: the companion starts the
    // game itself, so a game that was never updated stays old.
    needsUpdate:
      'needs the december 2026 velocidrone update (unity 6) or later. start the game once ' +
      'from its own launcher to get it. on windows it draws through direct3d 12, on macos ' +
      'through metal; no launch flag is needed.',
    trueLensA: 'turn ',
    trueLensB: ' off in the game if it feels slow. with it on the scan is drawn once for ' +
      'every extra camera, several times a frame.',
    // Companion Setup, above Fly. The symptom first: it is what makes them believe the
    // rest. The setting's name is what they go and change.
    setupTrueLensHead: 'your scans will be slow',
    setupTrueLensA: 'Turn ',
    setupTrueLensB:
      " off in VelociDrone's settings if the frame rate drops. With it on the scan is " +
      'drawn several times a frame.',
    // The mod ships inside this app, so a newer app is also the only way a newer mod -
    // and whatever a new capture needs from it - reaches this machine.
    setupAppUpdateHead: 'a newer version of this app is out',
    setupAppUpdateBody: 'The mod ships inside it: new scans may need it to show everything. ' +
      'Download it, open it, then press the mod button above.',
    setupAppUpdateButton: 'Download',
    loaderA: 'the loader is the official BepInEx 5.4.23.6 - ',
    loaderMid: ' on windows, ',
    loaderB: ' on macos. it is fetched from its own release and checked against a pinned digest.',
  },
  ja: {
    label: '使い方',
    step1a: 'companion をダウンロードして解凍し、',
    step1b: ' を起動する。Windows が警告を出したら ',
    step1c: ' を押して ',
    step1d: '。',
    macStep1a: '.dmg を開き、',
    macStep1b: ' を ',
    macStep1c: ' にドラッグして起動する。',
    step2a: '',
    step2b: ' を押す。押せないときは ',
    step2c: ' で VelociDrone のフォルダを指す。',
    step3a: '',
    step3b: ' からスキャンとトラックデータをダウンロードする。数百 MB あるのでしばし待つ。',
    step4a: '',
    step4b: ' を押し、VelociDrone でそのコースを名前で選ぶ。',
    download: 'companion をダウンロード',
    windows: 'Windows',
    macos: 'macOS',
    needsUpdate:
      '2026 年 12 月の VelociDrone のアップデート（Unity 6）以降が必要。ゲーム付属のランチャーから一度起動すると更新される。' +
      'Windows は Direct3D 12、macOS は Metal で描く。起動フラグは要らない。',
    trueLensA: 'ゲーム側の ',
    trueLensB: ' は、重いと感じたら切る。on の間は増えたカメラの数だけ、1 フレームに何度もスキャンを描く。',
    setupTrueLensHead: 'スキャンの描画が重くなる',
    setupTrueLensA: 'VelociDrone の設定で ',
    setupTrueLensB:
      ' が on になっている。1 フレームに何度もスキャンを描くので、フレームレートが落ちるなら切る。',
    setupAppUpdateHead: 'このアプリの新しい版が出ている',
    setupAppUpdateBody: 'mod はアプリの中に入っていて、新しいスキャンはそれが無いと全部は表示されないことがある。' +
      'ダウンロードして開き直し、上の mod のボタンを押す。',
    setupAppUpdateButton: 'ダウンロード',
    loaderA: 'ローダーは公式の BepInEx 5.4.23.6。Windows は ',
    loaderMid: '、macOS は ',
    loaderB: '。本家のリリースから取得し、固定した digest と照合する。',
  },
} as const satisfies Record<Lang, Record<string, string>>

const KEY = 'vdgs.lang'

/**
 * What to show before anyone has chosen: a remembered choice, else the browser's own
 * language, else English. Reading localStorage can throw outright in a private window or
 * with site data blocked, so a failure here falls back rather than taking the page down.
 */
export function initialLang(): Lang {
  try {
    const saved = localStorage.getItem(KEY)
    if (saved === 'en' || saved === 'ja') return saved
  } catch {
    /* no stored preference is reachable; fall through to the browser's */
  }
  const nav = typeof navigator === 'undefined' ? '' : navigator.language
  return nav.toLowerCase().startsWith('ja') ? 'ja' : 'en'
}

export function rememberLang(lang: Lang): void {
  try {
    localStorage.setItem(KEY, lang)
  } catch {
    /* the choice still applies to this page; it just will not outlive it */
  }
}
