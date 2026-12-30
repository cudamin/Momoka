import assert from 'node:assert/strict';
import fs from 'node:fs/promises';
import path from 'node:path';
import crypto from 'node:crypto';
import { pathToFileURL, fileURLToPath } from 'node:url';
import { createRequire } from 'node:module';

const [payloadArgument, outputArgument, managerArgument] = process.argv.slice(2);
if (!payloadArgument || !outputArgument) throw new Error('Usage: browser-tests.mjs <payload.json> <output-directory> [anonymous Emby maintabs snapshot]');
const payloadPath = path.resolve(payloadArgument);
const payload = JSON.parse(await fs.readFile(payloadPath, 'utf8'));
const output = path.resolve(outputArgument);
const insideTree = value => !path.relative(payload.tree, value).startsWith('..') && !path.isAbsolute(path.relative(payload.tree, value));
assert(insideTree(payloadPath) && insideTree(output), 'All evidence must stay in the exported worktree');
const sha = text => crypto.createHash('sha256').update(text).digest('hex').toUpperCase();
for (const [file, hash] of Object.entries(payload.sources)) assert.equal(sha(await fs.readFile(path.join(payload.tree, file))), hash, `Source changed after export: ${file}`);
assert.equal(sha(await fs.readFile(payload.coreAssembly)), payload.coreHash, 'The exported Release Core assembly changed');
const moduleRoot = process.env.MOMOKA_NODE_MODULES;
const require = moduleRoot ? createRequire(path.join(path.resolve(moduleRoot), '_momoka-tests.cjs')) : createRequire(import.meta.url);
const { chromium } = require('playwright');
const managerSource = managerArgument ? await fs.readFile(path.resolve(managerArgument), 'utf8') : null;
if (managerSource) assert(managerSource.includes('headerMiddle-withSectionTabs') && managerSource.includes('setTabVisible'), 'Expected the anonymous Emby maintabs snapshot, not an account/configuration file');
const launchOptions = { headless: true, args: ['--disable-background-networking', '--no-first-run'] };
if (process.env.MOMOKA_BROWSER_EXE) launchOptions.executablePath = path.resolve(process.env.MOMOKA_BROWSER_EXE);
else launchOptions.channel = 'msedge';
await fs.mkdir(output, { recursive: true });
const profile = path.join(output, 'browser-profile');
const context = await chromium.launchPersistentContext(profile, {
  ...launchOptions, viewport: { width: 1000, height: 640 }, serviceWorkers: 'block'
});
const browserVersion = context.browser()?.version();
const fixtureHash = sha(await fs.readFile(path.join(path.dirname(fileURLToPath(import.meta.url)), 'anonymous.html')));
const runnerHash = sha(await fs.readFile(fileURLToPath(import.meta.url)));
const fixturePath = path.resolve(path.dirname(fileURLToPath(import.meta.url)), 'anonymous.html');
const cases = [];
const errors = [];
let networkRequests = 0;
await context.route(/^(https?|wss?):/i, async route => { networkRequests++; await route.abort(); });
await fs.mkdir(output, { recursive: true });

async function createPage(product, options = {}) {
  const page = await context.newPage();
  page.on('pageerror', error => errors.push(error.message));
  await page.setViewportSize({ width: options.width || 1000, height: 640 });
  // Same document-created order as DashboardPage: native skin, then drawer/header policy.
  if (options.trackReady) {
    const instrumentation = `
      window.__momokaReadyMessages = [];
      window.chrome = { webview: { postMessage: message => window.__momokaReadyMessages.push(message) } };
      if (${Boolean(options.blockSkinStyle)}) {
        window.__momokaAppendChild = Element.prototype.appendChild;
        Element.prototype.appendChild = function (node) {
          if (node.id === 'momoka-native' || node.id === 'momoka-jellyfin') throw new Error('fixture blocks skin insertion');
          return window.__momokaAppendChild.call(this, node);
        };
      }
    `;
    await page.addInitScript({ content: instrumentation + payload.scripts[product].join('\n') });
  } else {
    for (const script of payload.scripts[product]) await page.addInitScript({ content: script });
  }
  const url = new URL(pathToFileURL(fixturePath));
  url.searchParams.set('product', product);
  if (options.nested === false) url.searchParams.set('nested', 'false');
  if (options.legacy) url.searchParams.set('legacy', 'true');
  if (options.absolute) url.searchParams.set('absolute', 'true');
  if (options.realHeader) url.searchParams.set('realHeader', 'true');
  await page.goto(url.href);
  if (managerSource && product === 'emby' && !options.withoutManager) await page.evaluate(source => fixture.installManager(source), managerSource);
  return page;
}
const tick = async page => { await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)))); };
const visible = (page, selector) => page.locator(selector).isVisible();
// Computed colours come back in the browser's own serialisation; compare channels and alpha.
function assertColor(value, rgb, alpha, label) {
  const parts = String(value).replace(/[^0-9.,]/g, '').split(',').map(Number);
  assert.equal(parts.slice(0, 3).join(','), rgb, `${label} (got ${value})`);
  assert(Math.abs(parts[3] - alpha) < 0.004, `${label} (got ${value})`);
}
async function noGlobalChrome(page) {
  // The production policy runs on requestAnimationFrame and re-runs from mutation/resize observers,
  // so a fresh document or a just-inserted tab bar may still be on its first painted frame. Poll
  // until the policy settles instead of assuming two frames, then fail with every escaped element.
  const ids = ['globalTitle', 'globalMenu', 'globalUser', 'serverDrawer', 'serverFooter'];
  const deadline = Date.now() + 2000;
  for (;;) {
    const escaped = [];
    for (const id of ids) if (await visible(page, `#${id}`)) escaped.push(id);
    if (!escaped.length) return;
    if (Date.now() >= deadline) assert.equal(escaped.length, 0, `Duplicate global chrome escaped: ${escaped.join(', ')}`);
    await page.evaluate(() => new Promise(resolve => requestAnimationFrame(resolve)));
  }
}
async function test(name, run) {
  const started = Date.now();
  try { await run(); cases.push({ name, passed: true, elapsedMs: Date.now() - started }); console.log(`PASS ${name}`); }
  catch (error) { cases.push({ name, passed: false, error: error.message }); console.error(`FAIL ${name}: ${error.message}`); }
}
async function tabsVisible(page, expected) {
  const observed = await page.evaluate(() => fixture.tabs.map(tab => getComputedStyle(tab).display !== 'none' && tab.getClientRects().length > 0));
  assert.deepEqual(observed, expected, 'Header ancestors must not hide available tabs or reveal denied tabs');
}
async function contentBelowHeader(page) {
  const geometry = await page.evaluate(() => {
    const header = document.getElementById('globalHeader').getBoundingClientRect();
    const title = document.querySelector('#pageContent .pageTitle').getBoundingClientRect();
    return { headerBottom: header.bottom, titleTop: title.top, width: document.documentElement.clientWidth, overflow: document.documentElement.scrollWidth };
  });
  assert(geometry.titleTop >= geometry.headerBottom, `Header overlaps content: ${JSON.stringify(geometry)}`);
  assert(geometry.overflow <= geometry.width + 1, 'Narrow tabs must not widen the whole document');
}

try {
  await test('both: upstream hide and inline display continue to own submit visibility', async () => {
    for (const product of ['emby', 'jellyfin']) {
      const page = await createPage(product);
      try {
        await page.evaluate(() => {
          const upstream = document.createElement('style');
          upstream.textContent = '.hide { display: none !important; }';
          document.head.prepend(upstream);
          const button = document.createElement('button');
          button.id = 'fixtureSubmit'; button.className = 'button-submit hide'; button.textContent = '保存';
          document.body.append(button);
        });
        await tick(page);
        assert.equal(await visible(page, '#fixtureSubmit'), false);
        await page.evaluate(() => document.getElementById('fixtureSubmit').classList.remove('hide'));
        assert.equal(await visible(page, '#fixtureSubmit'), true);
        await page.evaluate(() => { document.getElementById('fixtureSubmit').style.display = 'none'; });
        assert.equal(await visible(page, '#fixtureSubmit'), false);
      } finally { await page.close(); }
    }
  });
  await test('emby: actual contained header, page actions, headroom and drawer offsets remain usable', async () => {
    const page = await createPage('emby', { realHeader: true });
    try {
      await page.evaluate(() => {
        fixture.setTabs(['下载', '设置']);
        document.querySelector('.view').classList.add('page-withFullDrawer');
        window.backClicks = 0;
        document.getElementById('pageBack').addEventListener('click', () => backClicks++);
      });
      await tick(page);
      const check = async () => {
        const geometry = await page.evaluate(() => {
          const header = document.getElementById('globalHeader').getBoundingClientRect();
          const tab = fixture.tabs[1];
          const rect = tab.getBoundingClientRect();
          return { height: header.height, top: rect.top, bottom: rect.bottom, headerBottom: header.bottom,
            hit: tab.contains(document.elementFromPoint(rect.x + rect.width / 2, rect.y + rect.height / 2)),
            left: document.querySelector('.view').getBoundingClientRect().left };
        });
        assert(geometry.height > 0 && geometry.top >= 0 && geometry.bottom <= geometry.headerBottom && geometry.hit,
          `Original tabs must be painted and receive input inside the header: ${JSON.stringify(geometry)}`);
        assert.equal(geometry.left, 0, 'A hidden docked drawer must return its width to content');
        assert.equal(await visible(page, '#pageHeading'), true);
        assert.equal(await visible(page, '#globalMenu'), false);
        assert.equal(await visible(page, '#globalUser'), false);
        await page.locator('#tabsHost .emby-tab-button').nth(1).click();
        assert.equal(await page.locator('#panels .is-active').getAttribute('data-panel-index'), '1');
        await contentBelowHeader(page);
      };
      await check();
      await page.evaluate(() => document.getElementById('globalHeader').classList.add('headroom-hidden', 'headroom-scrolling'));
      await tick(page); await check();
      await page.locator('#pageBack').click();
      assert.equal(await page.evaluate(() => backClicks), 1);
      await page.screenshot({ path: path.join(output, 'emby-actual-header-wide.png') });
      await page.setViewportSize({ width: 360, height: 640 }); await tick(page); await check();
      await page.screenshot({ path: path.join(output, 'emby-actual-header-narrow.png') });
      await page.evaluate(() => { fixture.clear(); document.getElementById('pageHeading').textContent = '插件设置'; });
      await tick(page);
      assert.equal(await visible(page, '#pageHeading'), true, 'A page without tabs still owns its heading/actions');
      await page.evaluate(() => document.querySelector('.headerLeft').classList.add('hide'));
      await tick(page);
      assert.equal(await visible(page, '#globalHeader'), false, 'Upstream permissions also own title/actions');
      await page.evaluate(() => document.querySelector('.headerLeft').classList.remove('hide'));
      await tick(page);
      assert.equal(await visible(page, '#pageHelp'), true);
      const idleMutations = await page.evaluate(() => new Promise(resolve => {
        let count = 0;
        const observer = new MutationObserver(records => count += records.length);
        observer.observe(document.getElementById('globalHeader'), { attributes: true, attributeFilter: ['class'] });
        let frames = 0;
        function frame() {
          if (++frames < 8) requestAnimationFrame(frame);
          else { observer.disconnect(); resolve(count); }
        }
        requestAnimationFrame(frame);
      }));
      assert.equal(idleMutations, 0, 'An idle page must not rewrite header classes every animation frame');
    } finally { await page.close(); }
  });
  for (const product of ['emby', 'jellyfin']) await test(`${product}: long group headings and outlined inputs keep their content`, async () => {
    const page = await createPage(product, { width: 320 });
    try {
      await page.evaluate(() => {
        document.getElementById('pageContent').innerHTML = '<form class="dashboardGeneralForm"><div class="fieldsets"><fieldset id="settingCard"><legend id="longHeading">下载与转换设置：保留非常长的插件分组标题，窄窗口也要完整显示</legend><div class="fieldset-fields"><div class="fieldset-field"><label class="inputLabel" for="settingInput">下载保存目录</label><input class="emby-input" id="settingInput"><p class="fieldDescription">输入内容和功能说明应保持可见。</p></div></div></fieldset></div><div class="MuiOutlinedInput-root"><input aria-label="MUI input"><fieldset class="MuiOutlinedInput-notchedOutline" id="muiOutline"><legend><span>服务端地址</span></legend></fieldset></div></form>';
      });
      await tick(page);
      const geometry = await page.evaluate(() => {
        const title = document.getElementById('longHeading').getBoundingClientRect();
        const label = document.querySelector('.inputLabel').getBoundingClientRect();
        const input = document.getElementById('settingInput').getBoundingClientRect();
        const outline = getComputedStyle(document.getElementById('muiOutline'));
        return { titleBottom: title.bottom, labelTop: label.top, inputRight: input.right,
          viewport: innerWidth, overflow: document.documentElement.scrollWidth, outlinePadding: outline.paddingTop };
      });
      assert(geometry.titleBottom <= geometry.labelTop, `Wrapped group heading must not overlap the first field: ${JSON.stringify(geometry)}`);
      assert(geometry.inputRight <= geometry.viewport && geometry.overflow <= geometry.viewport + 1,
        `Nested settings padding must not push controls beyond the viewport: ${JSON.stringify(geometry)}`);
      assert.notEqual(geometry.outlinePadding, '48px', 'MUI outlined borders are not settings cards');
      await page.locator('#settingInput').fill('保留编辑中的目录');
      assert.equal(await page.locator('#settingInput').inputValue(), '保留编辑中的目录');
      await page.screenshot({ path: path.join(output, `${product}-settings-form-narrow.png`) });
    } finally { await page.close(); }
  });
  for (const product of ['emby', 'jellyfin']) {
    for (const options of product === 'emby' ? [{}, { nested: false }] : [{}, { legacy: true }, { legacy: true, absolute: true }]) {
      const label = product + (options.absolute ? '-legacy-absolute' : options.legacy ? '-legacy' : options.nested === false ? '-middle-sibling' : '-nested');
      await test(`${label}: parent visible, original nodes/clicks, global chrome hidden`, async () => {
        const page = await createPage(product, options);
        try {
          await page.evaluate(() => { fixture.setTabs(['转换', '设置', '转码', '色调映射']); window.originalList = fixture.list; window.originalTabs = fixture.tabs; });
          await tick(page);
          await page.screenshot({ path: path.join(output, `${label}-wide.png`) });
          await tabsVisible(page, [true, true, true, true]);
          await noGlobalChrome(page);
          assert.equal(await page.evaluate(() => fixture.list === originalList && fixture.tabs.every((tab, i) => tab === originalTabs[i])), true, 'The production script must not clone/reparent/replace tabs');
          await page.locator('#tabsHost .emby-tab-button, #tabsHost [role="tab"]').nth(3).click();
          assert.equal(await page.locator('#panels .is-active').getAttribute('data-panel-index'), '3', 'The existing tab handler must switch its panel');
          await contentBelowHeader(page);
          if (product === 'jellyfin' && !options.legacy) assert.equal(await visible(page, '#legacyMirror'), false, 'React must not reveal the hidden legacy mirror');
        } finally { await page.close(); }
      });
      await test(`${label}: SPA inserts/removes/reenters after retry timers, no-tab page has no header gap`, async () => {
        const page = await createPage(product, options);
        try {
          await noGlobalChrome(page);
          assert.equal(await visible(page, '#globalHeader'), false);
          await page.waitForTimeout(2800);
          await page.evaluate(() => fixture.setTabs(['新增插件页', '页面级设置']));
          await tick(page);
          await tabsVisible(page, [true, true]);
          await page.evaluate(() => fixture.clear());
          await tick(page);
          assert.equal(await visible(page, '#globalHeader'), false);
          assert.equal(await page.evaluate(() => getComputedStyle(document.documentElement).getPropertyValue('--momoka-page-tabs-height').trim()), '0px');
          await page.evaluate(() => fixture.setTabs(['网络', '证书', '代理']));
          await tick(page);
          await tabsVisible(page, [true, true, true]);
          await noGlobalChrome(page);
          assert.equal(await page.evaluate(() => document.querySelectorAll('#tabsHost .tabs-viewmenubar, #tabsHost [role="tablist"]').length), 1);
        } finally { await page.close(); }
      });
      await test(`${label}: upstream per-tab hide, hidden, CSS and parent permissions survive and restore`, async () => {
        const page = await createPage(product, options);
        try {
          await page.evaluate(() => {
            fixture.setTabs(['可用', '未授权', '动态权限'], [1]);
            fixture.tabs[2].hidden = true;
          });
          await tick(page);
          await tabsVisible(page, [true, false, false]);
          await page.evaluate(() => { fixture.tabs[0].style.display = 'none'; });
          await tick(page);
          assert.equal(await visible(page, '#globalHeader'), false, 'All denied tabs must collapse the header');
          await page.evaluate(() => { fixture.tabs[2].hidden = false; });
          await tick(page);
          await tabsVisible(page, [false, false, true]);
          for (const method of ['hide-class', 'hidden-attribute', 'inline-display', 'stylesheet-display', 'stylesheet-visibility']) {
            await page.evaluate(method => {
              const host = document.getElementById('tabsHost');
              if (method === 'hide-class') host.classList.add('hide');
              if (method === 'hidden-attribute') host.hidden = true;
              if (method === 'inline-display') host.style.display = 'none';
              if (method.startsWith('stylesheet')) {
                const style = document.createElement('style'); style.id = 'permission-style';
                style.textContent = '#tabsHost { ' + (method.endsWith('visibility') ? 'visibility:hidden' : 'display:none') + ' !important; }';
                document.head.append(style);
              }
            }, method);
            await tick(page);
            await tabsVisible(page, [false, false, false]);
            assert.equal(await visible(page, '#globalHeader'), false, `${method} must remain authoritative`);
            await page.evaluate(() => {
              const host = document.getElementById('tabsHost'); host.classList.remove('hide'); host.hidden = false; host.style.removeProperty('display');
              document.getElementById('permission-style')?.remove();
            });
            await tick(page);
            await tabsVisible(page, [false, false, true]);
          }
          await page.evaluate(() => document.getElementById('globalHeader').classList.add('hide'));
          await tick(page);
          await tabsVisible(page, [false, false, false]);
          await page.evaluate(() => document.getElementById('globalHeader').classList.remove('hide'));
          await tick(page);
          await tabsVisible(page, [false, false, true]);
          if (product === 'emby') {
            await page.evaluate(() => document.documentElement.classList.add('hiddenViewMenuBar'));
            await tick(page); await tabsVisible(page, [false, false, false]);
            await page.evaluate(() => document.documentElement.classList.remove('hiddenViewMenuBar'));
            await tick(page); await tabsVisible(page, [false, false, true]);
          }
          await noGlobalChrome(page);
        } finally { await page.close(); }
      });
      await test(`${label}: 320px horizontal scroll and keyboard reach the last tab`, async () => {
        const page = await createPage(product, { ...options, width: 320 });
        try {
          await page.evaluate(() => fixture.setTabs(['下载', '设置', '转换', '转码', '色调映射', '高级插件选项']));
          await tick(page);
          await tabsVisible(page, [true, true, true, true, true, true]);
          const buttons = page.locator('#tabsHost .emby-tab-button, #tabsHost [role="tab"]');
          await buttons.first().focus();
          for (let i = 0; i < 5; i++) await page.keyboard.press(product === 'jellyfin' && !options.legacy ? 'ArrowRight' : 'Tab');
          assert.equal(await buttons.last().evaluate(node => document.activeElement === node), true, 'Keyboard must still reach the final tab');
          await page.keyboard.press('Enter');
          assert.equal(await page.locator('#panels .is-active').getAttribute('data-panel-index'), '5');
          const scroll = await page.evaluate(() => {
            const last = fixture.tabs.at(-1).getBoundingClientRect();
            const scroller = document.querySelector('#tabsHost .MuiTabs-scroller, #tabsHost .tabs-viewmenubar');
            return { left: last.left, right: last.right, width: innerWidth, overflow: scroller.scrollWidth > scroller.clientWidth, scrolled: scroller.scrollLeft };
          });
          assert(scroll.overflow && scroll.scrolled > 0, `The existing horizontal scroller must remain usable: ${JSON.stringify(scroll)}`);
          assert(scroll.left >= -1 && scroll.right <= scroll.width + 1, 'Keyboard-focused tab is clipped by its header parent');
          await contentBelowHeader(page);
          await noGlobalChrome(page);
          await page.screenshot({ path: path.join(output, `${label}-narrow.png`) });
          await page.setViewportSize({ width: 1920, height: 640 }); await tick(page); await contentBelowHeader(page);
          const firstTop = await buttons.first().evaluate(node => node.getBoundingClientRect().top);
          assert(firstTop >= 0, 'Legacy wide-layout negative headerTabs margin must not lift tabs above the viewport');
          await page.screenshot({ path: path.join(output, `${label}-large.png`) });
        } finally { await page.close(); }
      });
    }
  }
  for (const product of ['emby', 'jellyfin']) await test(`${product}: live skin changes retain the active editor, selection and single ready signal`, async () => {
    const page = await createPage(product, { trackReady: true, width: 320 });
    const readings = [];
    try {
      await page.waitForFunction(() => window.__momokaReadyMessages.length === 1, null, { timeout: 2000 });
      await page.evaluate(() => {
        document.getElementById('pageContent').insertAdjacentHTML('beforeend',
          '<form class="dashboardGeneralForm"><div class="fieldsets"><fieldset id="liveCard"><legend>下载设置</legend>' +
          '<div class="fieldset-fields"><div class="fieldset-field"><label class="inputLabel" for="livePath">保存目录</label>' +
          '<input class="emby-input" id="livePath"></div></div></fieldset></div></form>');
        window.originalEditor = document.getElementById('livePath');
      });
      const draft = '未保存的目录';
      await page.locator('#livePath').fill(draft);
      await page.keyboard.press('Home');
      await page.keyboard.press('Shift+ArrowRight');
      // Fixed expectations from the default and system-light palettes, independent of script output.
      const dark = ['rgb(12, 17, 22)', 'rgb(242, 246, 250)', '#6EE7C5'];
      const light = ['rgb(241, 243, 246)', 'rgb(21, 24, 29)', '#2E7D32'];
      for (const stage of ['initial', 'light', 'opaque', 'restored']) {
        if (stage !== 'initial') {
          const applied = await page.evaluate(script => (0, eval)(script), payload.updates[stage]);
          assert.equal(applied, true, stage);
          // A delayed copy of the initial skin must not overwrite newer variables or signal ready again.
          if (stage === 'light') await page.evaluate(script => (0, eval)(script), payload.scripts[product][0]);
        }
        await tick(page);
        const state = await page.evaluate(async () => {
          const input = document.getElementById('livePath');
          const card = document.getElementById('liveCard');
          const nodes = [document.body, card, input];
          await Promise.all(nodes.flatMap(node => node.getAnimations()).filter(a => a instanceof CSSTransition).map(a => a.finished));
          return {
            canvas: getComputedStyle(document.body).backgroundColor, text: getComputedStyle(document.body).color,
            accent: getComputedStyle(document.documentElement).getPropertyValue('--momoka-accent').trim(),
            card: getComputedStyle(card).backgroundColor, field: getComputedStyle(input).backgroundColor,
            editor: input === window.originalEditor && document.activeElement === input,
            value: input.value, selection: [input.selectionStart, input.selectionEnd],
            styles: document.querySelectorAll('style#momoka-native,style#momoka-jellyfin').length,
            ready: window.__momokaReadyMessages
          };
        });
        readings.push({ stage, state });
        const isLight = stage === 'light' || stage === 'opaque';
        const expected = isLight ? light : dark;
        assert.deepEqual([state.canvas, state.text, state.accent], expected, stage);
        assert.equal(state.editor, true, stage + ' must preserve the original focused input');
        assert.equal(state.field, expected[0], stage);
        if (stage === 'opaque') assert.equal(state.card, 'rgb(232, 235, 239)', stage);
        else assertColor(state.card, '255,255,255', isLight ? 0.702 : 0.051, stage);
        assert.equal(state.value, draft, stage);
        assert.deepEqual(state.selection, [0, 1], stage);
        assert.equal(state.styles, 1, stage);
        assert.deepEqual(state.ready, ['momoka:content-ready'], stage);
        if (stage === 'restored') assert.deepEqual(state, readings[0].state);
        await page.screenshot({ path: path.join(output, `${product}-live-${stage}.png`) });
      }
    } finally {
      await page.close();
      await fs.writeFile(path.join(output, `${product}-live.json`), JSON.stringify(readings, null, 2) + '\n');
    }
  });
  await test('both: skin applies native card, input and switch metrics', async () => {
    for (const product of ['emby', 'jellyfin']) {
      const page = await createPage(product);
      try {
        await page.evaluate(() => {
          document.getElementById('pageContent').innerHTML =
            '<div class="readOnlyContent" id="pageShell" style="--background-hue:0;--background-saturation:0%;' +
            '--background-lightness:12.5%;background-color:hsl(var(--background-hue),' +
            'var(--background-saturation),var(--background-lightness))">' +
            '<form class="dashboardGeneralForm"><div class="fieldsets"><fieldset id="settingCard"><legend>常规</legend>' +
            '<div class="fieldset-fields"><div class="fieldset-field"><label class="inputLabel" for="skinInput">路径</label>' +
            '<input class="emby-input" id="skinInput"></div>' +
            '<label class="emby-toggle-label"><input type="checkbox" class="emby-toggle" id="skinToggle">' +
            '<span class="toggleSwitch" id="skinSwitch"></span><span>启用</span></label></div></fieldset></div>' +
            '<div class="MuiOutlinedInput-root" id="muiRoot"><input id="muiInput">' +
            '<fieldset class="MuiOutlinedInput-notchedOutline" id="muiOutline"><legend><span>地址</span></legend></fieldset></div></form></div>';
        });
        await tick(page);
        const metrics = await page.evaluate(() => {
          const card = getComputedStyle(document.getElementById('settingCard'));
          const input = document.getElementById('skinInput');
          const inputStyle = getComputedStyle(input);
          const knob = document.getElementById('skinSwitch').getBoundingClientRect();
          const root = getComputedStyle(document.documentElement);
          return {
            radius: card.borderTopLeftRadius,
            cardBg: card.backgroundColor,
            inputHeight: Math.round(input.getBoundingClientRect().height),
            inputRadius: inputStyle.borderTopLeftRadius,
            inputBg: inputStyle.backgroundColor,
            switchWidth: Math.round(knob.width),
            switchHeight: Math.round(knob.height),
            muiBorder: getComputedStyle(document.getElementById('muiRoot')).borderTopWidth,
            notchBorder: getComputedStyle(document.getElementById('muiOutline')).borderTopWidth,
            cardVar: root.getPropertyValue('--momoka-card-bg').trim(),
            canvasVar: root.getPropertyValue('--momoka-canvas').trim(),
            pageBg: getComputedStyle(document.getElementById('pageShell')).backgroundColor,
            pageRadius: getComputedStyle(document.getElementById('pageShell')).borderTopLeftRadius,
            scrollbarColor: root.scrollbarColor
          };
        });
        assert.equal(metrics.radius, '16px', `${product}: cards use EgCardCornerRadius`);
        assertColor(metrics.cardBg, '255,255,255', 0.051, `${product}: cards use the 5% white card layer`);
        assert.equal(metrics.cardVar, 'rgba(255, 255, 255, 0.051)', `${product}: card variable reaches the page`);
        assert.notEqual(metrics.canvasVar, '', `${product}: canvas variable reaches the page`);
        assert.equal(metrics.pageBg, 'rgb(12, 17, 22)',
          `${product}: a container's own --background-* must not pull the page back to its theme`);
        assert.equal(metrics.pageRadius, '0px',
          `${product}: the page content wrapper is not a card`);
        assert.equal(metrics.scrollbarColor, 'auto',
          `${product}: page scrollbar-color is reset so the thin capsule applies`);
        assert.equal(metrics.inputHeight, 32, `${product}: inputs are 32 high`);
        assert.equal(metrics.inputRadius, '10px', `${product}: inputs use EgSearchCornerRadius`);
        assertColor(metrics.inputBg, '255,255,255', 0.059, `${product}: inputs use the official control fill`);
        assert.equal(metrics.switchWidth, 40, `${product}: switch track is 40 wide`);
        assert.equal(metrics.switchHeight, 20, `${product}: switch track is 20 high`);
        if (product === 'jellyfin') {
          assert.equal(metrics.muiBorder, '1px', 'outlined input draws the single border');
          assert.equal(metrics.notchBorder, '0px', 'the Material notch must not draw a second border');
        }
      } finally { await page.close(); }
    }
  });
  await test('emby: dashboard heading icon buttons retain their upstream icon font', async () => {
    const page = await createPage('emby');
    try {
      await page.evaluate(() => {
        // Emby 4.10.3.0 dashboard/dashboard.html and modules/emby-elements/emby-button/emby-button.js:
        // emby-sectiontitle appends an i.md-icon.secondaryText beside its h2, not inside a text button.
        const upstream = document.createElement('style');
        upstream.textContent = '.md-icon { font-family: "Fixture Emby Icons"; } .material-icons { font-family: "Fixture Material Icons"; }';
        document.head.append(upstream);
        document.getElementById('pageContent').innerHTML =
          '<div class="dashboardSection"><div class="sectionTitleContainer">' +
          '<a is="emby-sectiontitle" class="emby-button button-link sectionTitleTextButton sectionTitleTextButton-link">' +
          '<h2 class="sectionTitle sectionTitleText-withseeall">活动日志</h2>' +
          '<i id="activityMoreIcon" class="md-icon sectionTitleMoreIcon secondaryText autortl">&#xe5e1;</i></a></div>' +
          '<p id="secondaryLabel" class="secondaryText">匿名辅助说明</p><h2 class="sectionTitle">邻近按钮' +
          '<button id="headingIcon" class="emby-button md-icon" aria-label="更多活动">&#xe5cc;</button>' +
          '<button id="materialHeadingIcon" class="emby-button material-icons" aria-label="更多日志">chevron_right</button>' +
          '<button id="nestedHeadingIcon" class="emby-button" aria-label="嵌套图标"><span class="md-icon">&#xe5cc;</span></button>' +
          '<button id="headingTextButton" class="emby-button">查看日志</button></h2></div>';
      });
      await tick(page);
      const fonts = await page.evaluate(() => {
        const font = selector => getComputedStyle(document.querySelector(selector)).fontFamily;
        return {
          heading: font('.sectionTitle'),
          icon: font('#headingIcon'),
          material: font('#materialHeadingIcon'),
          nested: font('#nestedHeadingIcon .md-icon'),
          text: font('#headingTextButton'),
          activityMore: font('#activityMoreIcon'),
          secondary: font('#secondaryLabel'),
          ui: font('body')
        };
      });
      await fs.writeFile(path.join(output, 'emby-dashboard-icon-fonts.json'), JSON.stringify(fonts, null, 2) + '\n');
      assert.equal(fonts.activityMore, '"Fixture Emby Icons"',
        'The activity heading chevron must keep its icon font even with secondaryText');
      assert.equal(fonts.icon, '"Fixture Emby Icons"',
        'An icon-only button must retain the font that maps its upstream glyph');
      assert.equal(fonts.material, '"Fixture Material Icons"',
        'A ligature icon button must retain its upstream icon font');
      assert.equal(fonts.nested, '"Fixture Emby Icons"', 'Nested button icons retain the same font contract');
      assert.equal(fonts.text, fonts.heading, 'Ordinary text buttons continue to inherit their heading font');
      assert.equal(fonts.secondary, fonts.ui, 'Ordinary secondary text keeps the UI font');
    } finally { await page.close(); }
  });
  await test('emby: active session progress stays below the poster and playback time', async () => {
    const page = await createPage('emby');
    const measurements = [];
    try {
      await page.evaluate(() => {
        // Minimal geometry from Emby 4.10.3.0 modules/cardbuilder/card.css and dashboard/dashboard.css.
        // cardbuilder.js renders sideFooter cards with a 5.4em image; the progress footer uses that
        // same offset from the card box, so adding generic panel padding breaks their shared origin.
        const upstream = document.createElement('style');
        upstream.textContent =
          '.cardBox { padding:0!important; margin:.74em; position:relative; }' +
          '.cardBox-sideFooter { display:flex; flex-direction:row; overflow:hidden; }' +
          '.activeSession .cardBox-sideFooter { flex-wrap:wrap; }' +
          '.cardImageContainer-sideFooter { width:5.4em; height:5.4em; flex-shrink:0; }' +
          '.cardFooterContent { flex-grow:1; display:flex; flex-direction:column; justify-content:center; overflow:hidden; }' +
          '.activeSession .cardFooterContent { max-width:calc(100% - 6em); }' +
          '.cardFooterContent-start { text-align:start; padding:0 .75em; }' +
          '.cardFooter-side { padding-top:0; padding-bottom:0; }' +
          '.cardText { padding:0; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }' +
          '.innerCardFooter { position:absolute; left:0; right:0; overflow:hidden; }' +
          '.activeSession .innerCardFooter { top:5.4em; bottom:initial; }' +
          '.cardSideFooter-bottomsections { flex-basis:100%; }';
        document.head.append(upstream);
        document.getElementById('pageContent').innerHTML =
          '<div class="dashboardSection"><h2 class="sectionTitle">正在播放</h2>' +
          '<div class="activeSession"><div id="sessionCard" class="cardBox visualCardBox cardBox-sideFooter">' +
          '<div id="sessionPoster" class="cardContent cardImageContainer cardImageContainer-sideFooter">' +
          '<svg width="50" height="75" viewBox="0 0 50 75" aria-label="匿名海报"><rect width="50" height="75" fill="#6b5066"/><text x="8" y="42" fill="white" font-size="13">影片</text></svg></div>' +
          '<div class="cardFooterContent cardFooterContent-start"><div class="cardFooter cardFooter-side">' +
          '<div class="cardText cardText-first">匿名剧集</div>' +
          '<div class="cardText cardText-secondary">S1:E21 - 很长的匿名剧集标题</div>' +
          '<div id="sessionTime" class="cardText cardText-secondary">27:09 / 58:59</div></div></div>' +
          '<div class="innerCardFooter"><div id="sessionProgress" class="itemProgressBar cardProgressBarContainer">' +
          '<div class="itemProgressBarForeground" style="width:46%;height:100%"></div></div></div>' +
          '<div class="cardSideFooter-bottomsections activeSession-bottomsections"><div class="activeSession-bottomsection">' +
          '匿名播放器 · 直接播放</div></div></div></div></div>';
      });
      for (const theme of ['dark', 'light']) {
        if (theme === 'light') await page.evaluate(payload.updates.light);
        for (const width of [1000, 360]) {
          await page.setViewportSize({ width, height: 640 });
          await tick(page);
          await page.locator('#sessionCard').scrollIntoViewIfNeeded();
          const geometry = await page.evaluate(() => {
            const bounds = id => {
              const rect = document.getElementById(id).getBoundingClientRect();
              return { top: rect.top, bottom: rect.bottom, left: rect.left, right: rect.right, height: rect.height };
            };
            return { card: bounds('sessionCard'), poster: bounds('sessionPoster'), time: bounds('sessionTime'), progress: bounds('sessionProgress') };
          });
          measurements.push({ theme, width, ...geometry });
          await page.screenshot({ path: path.join(output, `emby-active-session-${theme}-${width}.png`) });
        }
      }
      await fs.writeFile(path.join(output, 'emby-active-session-geometry.json'), JSON.stringify(measurements, null, 2) + '\n');
      for (const { theme, width, poster, time, progress } of measurements) {
        const label = `${theme} at ${width}px`;
        assert(progress.top >= poster.bottom - 1, `${label}: progress crosses the poster (${JSON.stringify({ poster, progress })})`);
        assert(progress.top >= time.bottom - 1, `${label}: progress crosses the playback time (${JSON.stringify({ time, progress })})`);
        assert(progress.height > 0, `${label}: the progress indicator remains visible`);
      }
    } finally { await page.close(); }
  });
  await test('emby: dashboard lists share the section card surface', async () => {
    const page = await createPage('emby');
    try {
      await page.evaluate(() => {
        document.getElementById('pageContent').innerHTML =
          '<div class="dashboardSections"><div class="dashboardSection" id="dashboardCard">' +
          '<h3>服务器</h3><div class="flex"><div class="paperList" id="dashboardList" style="padding:1em">' +
          '<p>版本与服务器地址</p><p class="infoBanner" id="dashboardInfo">需要重启服务器</p></div></div></div>' +
          '<div class="paperList" id="standaloneList">独立列表</div></div>';
      });
      await tick(page);
      const metrics = await page.evaluate(() => {
        const style = selector => getComputedStyle(document.querySelector(selector));
        const card = style('#dashboardCard');
        const list = style('#dashboardList');
        const standalone = style('#standaloneList');
        return {
          cardRadius: card.borderTopLeftRadius,
          cardBackground: card.backgroundColor,
          listRadius: list.borderTopLeftRadius,
          listBackground: list.backgroundColor,
          listBorder: list.borderTopWidth,
          listPadding: list.padding,
          infoBackground: style('#dashboardInfo').backgroundColor,
          infoRadius: style('#dashboardInfo').borderTopLeftRadius,
          standaloneBackground: standalone.backgroundColor,
          standaloneRadius: standalone.borderTopLeftRadius,
          infoVisible: document.querySelector('#dashboardInfo').getClientRects().length > 0
        };
      });
      assert.equal(metrics.cardRadius, '16px', 'The dashboard section keeps the shared card radius');
      assertColor(metrics.cardBackground, '255,255,255', 0.051, 'The dashboard section keeps the shared card surface');
      assert.equal(metrics.listRadius, '0px', 'The nested list no longer draws another card');
      assert.equal(metrics.listBackground, 'rgba(0, 0, 0, 0)', 'The nested list uses its section surface');
      assert.equal(metrics.listBorder, '0px', 'The nested list has no second card border');
      assert.equal(metrics.listPadding, '0px', 'Inline server markup does not add a second card inset');
      assert.equal(metrics.infoBackground, 'rgba(0, 0, 0, 0)',
        'An update/restart notice no longer draws another card surface');
      assert.equal(metrics.infoRadius, '0px', 'An inline notice keeps the page layout without a card shape');
      assertColor(metrics.standaloneBackground, '255,255,255', 0.051,
        'Lists outside dashboard cards retain their shared-card appearance');
      assert.equal(metrics.standaloneRadius, '16px', 'Standalone lists retain their shared card radius');
      assert.equal(metrics.infoVisible, true, 'Dashboard server information remains visible');
      await page.screenshot({ path: path.join(output, 'emby-dashboard-card.png') });
      await page.setViewportSize({ width: 320, height: 640 });
      await tick(page);
      assert.equal(await visible(page, '#dashboardInfo'), true, 'The card content remains visible at narrow width');
      await page.screenshot({ path: path.join(output, 'emby-dashboard-card-narrow.png') });
    } finally { await page.close(); }
  });
  await test('both: content is not ready until the production skin stylesheet is installed', async () => {
    for (const product of ['emby', 'jellyfin']) {
      const page = await createPage(product, { trackReady: true, blockSkinStyle: true });
      try {
        await page.waitForTimeout(1700);
        assert.equal(await page.evaluate(() => document.querySelector('.content-primary')?.innerText.trim().length > 0), true,
          `${product}: fixture content is ready while style insertion is blocked`);
        assert.deepEqual(await page.evaluate(() => window.__momokaReadyMessages), [],
          `${product}: failed style insertion must not reveal the unskinned page`);

        await page.evaluate(() => { Element.prototype.appendChild = window.__momokaAppendChild; });
        await page.evaluate(script => (0, eval)(script), payload.scripts[product][0]);
        await page.waitForFunction(() => window.__momokaReadyMessages?.length === 1, null, { timeout: 2000 });
        const applied = await page.evaluate(id => {
          const style = document.getElementById(id);
          return {
            parentIsHead: style?.parentNode === document.head,
            lastInHead: document.head.lastElementChild === style,
            rules: style?.sheet?.cssRules.length || 0,
            windowColor: getComputedStyle(document.documentElement).getPropertyValue('--momoka-window').trim(),
            ready: window.__momokaReadyMessages
          };
        }, product === 'emby' ? 'momoka-native' : 'momoka-jellyfin');
        assert.equal(applied.parentIsHead, true, `${product}: production skin is installed in head`);
        assert.equal(applied.lastInHead, true, `${product}: production skin owns the final head slot`);
        assert(applied.rules > 0, `${product}: browser parsed the production skin rules`);
        assert.notEqual(applied.windowColor, '', `${product}: production skin variables are active`);
        assert.deepEqual(applied.ready, ['momoka:content-ready'], `${product}: report readiness once after applying the skin`);
      } finally { await page.close(); }
    }
  });
  await test('both: skin style stays last in head when the page inserts its own', async () => {
    for (const product of ['emby', 'jellyfin']) {
      const page = await createPage(product);
      try {
        await tick(page);
        const own = product === 'emby' ? 'momoka-native' : 'momoka-jellyfin';
        assert.equal(await page.evaluate(() => document.head.lastElementChild?.id || ''), own,
          `${product}: skin owns the last head slot`);
        await page.evaluate(() => {
          const late = document.createElement('style');
          late.id = 'late-upstream';
          late.textContent = '.late-upstream { color: inherit; }';
          document.head.append(late);
        });
        await tick(page);
        assert.equal(await page.evaluate(() => document.head.lastElementChild?.id || ''), own,
          `${product}: a late upstream stylesheet must not outrank the skin`);
        assert.equal(await page.locator('#late-upstream').count(), 1, 'the upstream stylesheet stays in the document');
      } finally { await page.close(); }
    }
  });
  await test('jellyfin: local AppBar and dialog backdrop are not global navigation', async () => {
    const page = await createPage('jellyfin');
    try {
      await page.evaluate(() => {
        fixture.setTabs(['媒体库', '显示']);
        document.getElementById('pageContent').insertAdjacentHTML('beforeend', '<div id="localToolbar" class="MuiPaper-root MuiAppBar-root"><button>页面操作</button></div><div role="dialog"><div id="dialogBackdrop" class="MuiBackdrop-root"></div></div>');
      });
      await tick(page); await tabsVisible(page, [true, true]);
      assert.equal(await visible(page, '#localToolbar'), true, 'Do not hide every MUI AppBar');
      assert.equal(await visible(page, '#dialogBackdrop'), true, 'Do not hide every MUI backdrop');
      await noGlobalChrome(page);
    } finally { await page.close(); }
  });
  await test('both: repeated production script injection is idempotent', async () => {
    for (const product of ['emby', 'jellyfin']) {
      const page = await createPage(product);
      try {
        await page.evaluate(() => fixture.setTabs(['下载', '设置'])); await tick(page);
        for (const script of payload.scripts[product]) await page.evaluate(script);
        await tick(page); await tabsVisible(page, [true, true]);
        assert.equal(await page.locator('#momoka-page-tabs').count(), 1);
        assert.equal(await page.evaluate(() => document.querySelectorAll('#tabsHost .tabs-viewmenubar, #tabsHost [role="tablist"]').length), 1);
        await noGlobalChrome(page);
      } finally { await page.close(); }
    }
  });
} finally {
  await context.close();
  const report = { coreHash: payload.coreHash, sources: payload.sources, browser: process.env.MOMOKA_BROWSER_EXE || 'msedge', browserVersion, fixtureHash, runnerHash, upstreamManagerHash: managerSource ? sha(managerSource) : null, networkRequests, pageErrors: errors, cases, passed: cases.filter(row => row.passed).length, failed: cases.filter(row => !row.passed).length, skipped: 0 };
  await fs.writeFile(path.join(output, 'report.json'), JSON.stringify(report, null, 2) + '\n');
  console.log(`Total ${cases.length}: passed ${report.passed}, failed ${report.failed}, skipped 0; network requests ${networkRequests}; page errors ${errors.length}`);
  if (report.failed || networkRequests || errors.length) process.exitCode = 1;
}
