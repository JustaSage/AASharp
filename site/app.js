const menu = document.querySelector('#menu');
const nav = document.querySelector('#navigation');
function setMenu(open) {
  menu.setAttribute('aria-expanded', String(open));
  menu.setAttribute('aria-label', open ? '收起导航' : '展开导航');
  nav.classList.toggle('open', open);
}
menu.addEventListener('click', () => setMenu(!nav.classList.contains('open')));
document.addEventListener('click', event => {
  if (!menu.contains(event.target)) setMenu(false);
});
document.addEventListener('keydown', event => {
  if (event.key === 'Escape' && nav.classList.contains('open')) {
    setMenu(false);
    menu.focus();
  }
});

const scenes = [
  ['帮我把两个号的日常都刷完', '核对当前设备和 MAA 配置', '预览勾选的日常，排除集成战略和仓库识别', '核对两个已保存账号，逐号唤醒并执行'],
  ['按「主号」「小号」两份配置依次清日常', '核对配置名称、设备和唤醒设置', '每次切换后，确认唤醒成功再跑该号日常', '全部完成后恢复起始配置，游戏保留最后一个账号'],
  ['MuMu 开着应用保活，帮我检查截图和触控', '确认 MAA 已连接到目标实例并处于空闲状态', '从 MaaCore 获取画面，核对游戏显示屏', '分别报告截图和触控增强状态，不点击游戏'],
  ['看看刚才为什么失败，先别重试', '检查 MAA 窗口和设备连接状态', '对照任务回执与最近的运行日志', '说明失败原因和建议，不自动重跑'],
  ['下次定时是几点？退出 MAA 还能启动吗？', '读取 MAA 已启用的定时和配置', '核对 Windows 唤醒登记，检查时间冲突', '报告下次执行和唤醒时间，不更改计划'],
];
const phrase = document.querySelector('#phrase');
const plan = document.querySelector('#plan');
const buttons = document.querySelectorAll('[data-scene]');
for (const button of buttons) {
  button.addEventListener('click', () => {
    buttons.forEach(item => item.setAttribute('aria-pressed', String(item === button)));
    const [message, ...steps] = scenes[button.dataset.scene];
    phrase.textContent = message;
    plan.replaceChildren(...steps.map(text => {
      const li = document.createElement('li');
      li.textContent = text;
      return li;
    }));
  });
}

const tabs = [...document.querySelectorAll('.methods [role="tab"]')];
function chooseTab(active) {
  for (const tab of tabs) {
    const chosen = active === tab;
    tab.setAttribute('aria-selected', String(chosen));
    tab.tabIndex = chosen ? 0 : -1;
    document.getElementById(tab.getAttribute('aria-controls')).hidden = !chosen;
  }
}
for (const [index, tab] of tabs.entries()) {
  tab.addEventListener('click', () => chooseTab(tab));
  tab.addEventListener('keydown', event => {
    const next = { ArrowRight: index + 1, ArrowLeft: index - 1, Home: 0, End: tabs.length - 1 }[event.key];
    if (next === undefined) return;
    event.preventDefault();
    const target = tabs[(next + tabs.length) % tabs.length];
    chooseTab(target);
    target.focus();
  });
}
document.querySelector('a[href="#architecture"]').addEventListener('click', () => {
  document.getElementById('architecture').open = true;
});
const toast = document.querySelector('.toast');
let timer;
function notify(message) {
  toast.textContent = message;
  toast.classList.add('show');
  clearTimeout(timer);
  timer = setTimeout(() => toast.classList.remove('show'), 3200);
}
for (const button of document.querySelectorAll('[data-copy]')) {
  const label = button.querySelector('span');
  const original = label.textContent;
  const mark = button.querySelector('use');
  let reset;
  button.addEventListener('click', async () => {
    const source = document.getElementById(button.dataset.copy);
    try {
      await navigator.clipboard.writeText(source.textContent);
      mark.setAttribute('href', '#check');
      label.textContent = '复制成功';
      notify(source.id === 'shell-command' ? '已复制命令，请粘贴到 Windows PowerShell' : source === phrase ? '已复制示例，请在安装后发给 AI 助手' : '已复制安装指令，请粘贴给能操作本机的助手');
      clearTimeout(reset);
      reset = setTimeout(() => {
        mark.setAttribute('href', '#copy');
        label.textContent = original;
      }, 2400);
    } catch {
      if (source.id === 'prompt') chooseTab(tabs[0]);
      source.scrollIntoView({block: 'center'});
      const range = document.createRange();
      range.selectNodeContents(source);
      const selection = window.getSelection();
      selection.removeAllRanges();
      selection.addRange(range);
      notify('浏览器未允许写入剪贴板，已选中文字，请手动复制');
    }
  });
}
