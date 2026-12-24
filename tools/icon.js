// 画程序图标的各个尺寸（i16.png … i256.png），再用 convert i*.png icon.ico 合成。用法: node icon.js WPF-UI源码/src/Wpf.Ui
const { chromium } = require('playwright'); const fs = require('fs');
(async () => {
  const font = fs.readFileSync(process.argv[2] + '/Resources/Fonts/FluentSystemIcons-Filled.ttf').toString('base64');
  const b = await chromium.launch();
  for (const s of [16, 20, 24, 32, 40, 48, 64, 128, 256]) {
    const k = s <= 24 ? .72 : s <= 48 ? .66 : .6;
    const p = await b.newPage({ viewport: { width: s, height: s } });
    await p.setContent(`<style>@font-face{font-family:FI;src:url(data:font/ttf;base64,${font})}*{margin:0}html,body{background:transparent}</style><div style="width:${s}px;height:${s}px;border-radius:${s * .23}px;background:linear-gradient(135deg,#5B8DFF,#3355E0 60%,#4A3FD0);display:flex;align-items:center;justify-content:center;color:#fff;font:${s * k}px/1 FI">${String.fromCodePoint(0xF13A)}</div>`);
    await p.evaluate(() => document.fonts.ready); await p.waitForTimeout(100);
    await p.screenshot({ path: `i${s}.png`, omitBackground: true }); await p.close();
  }
  await b.close();
})();
