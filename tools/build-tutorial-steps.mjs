// 从工作区根目录的《教程重写框架.md》生成内嵌教程数据。
// 运行：node tools/build-tutorial-steps.mjs
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const mdPath = path.resolve(root, '..', '教程重写框架.md');
const outPath = path.join(root, 'tutorial-assets', 'steps.json');
const previous = JSON.parse(fs.readFileSync(outPath, 'utf8'));
const md = fs.readFileSync(mdPath, 'utf8').replace(/\r\n?/g, '\n');

const normalize = (s) => (s || '').replace(/\r\n?/g, '\n').trim();
const isNone = (s) => /^(?:无|（本步无需发送消息）|\(本步无需发送消息\))?$/.test(normalize(s));
const unescapeMarkdown = (s) => (s || '').replace(/\\([\\`*_{}\[\]()#+\-.!|~>])/g, '$1');
const content = (s) => isNone(s) ? '' : unescapeMarkdown(normalize(s));
const cleanTitle = (s) => unescapeMarkdown(normalize(s).split(/\n/)[0].split(/={3,}/)[0].trim());

function section(body, name) {
  const m = body.match(new RegExp('【' + name + '】([\\s\\S]*?)(?=【[^】]+】|$)'));
  return m ? m[1] : '';
}

const slugs = ['uninstall', 'install', 'restart', 'analyze', 'first-check', 'second-check', 'share'];
const banner = '插件作者不是我，我只是免费给小白提供教程';
// 第七步内的重复 STEP 06 是误粘贴的旧片段，不能当作第八个步骤；下面解析第七步时截断。
const parts = md.split(/(?=^STEP\s+\d+\s+id=[^\n]*$)/m)
  .filter((part) => /^STEP\s+\d+\s+id=/.test(part)).slice(0, 7);
if (parts.length !== 7) throw new Error('Expected 7 STEP blocks, got ' + parts.length);

const steps = parts.map((part, index) => {
  const order = index + 1;
  const header = part.match(/^STEP\s+(\d+)\s+id=([^\n]*)$/m);
  if (!header || Number(header[1]) !== order) throw new Error('Bad STEP header at order ' + order);
  // 第七步当前手写稿粘贴了上一段内容。只读取它自己粘贴的标题与第一段操作说明。
  let body = part.slice(header[0].length).replace(/\nSTEP\s+\d+\s+id=[\s\S]*$/, '\n');
  const title = cleanTitle(section(body, '步骤标题'));
  const instruction = content(section(body, '操作说明'));
  let prompt = content(section(body, '要发送的话'));
  const expected = content(section(body, '预期结果'));
  const notes = normalize(section(body, '注意事项')).split('\n')
    .map((line) => unescapeMarkdown(line.trim()))
    .filter((line) => line && !isNone(line) && !/^[=\-_]{3,}$/.test(line));
  if (!title) throw new Error('Empty title at STEP ' + order);

  if (order === 4) {
    // 把硬编码路径替换成下载后写入的真实路径，并确保引用位于正文最前。
    const oldPath = /@[^\s，。]*?dsh-purge-1\.1\.71\.zip\s*/i;
    if (!oldPath.test(prompt)) throw new Error('STEP 04 hand-written attachment path not found');
    prompt = prompt.replace(oldPath, '该安装包').replace(/\s+/g, ' ').trim();
    if (!prompt.startsWith('该安装包')) prompt = '该安装包 ' + prompt.replace(/^对比/, '对比');
    prompt = '@{{SAVED_PATH}} 对比现在本机补丁和该安装包，把该文件内独有补丁全部补充到本机。注意，不要安装该插件到本机插件库';
  }
  if (order === 5) prompt = '@{{SAVED_PATH}} ' + prompt.replace(/^@\{\{SAVED_PATH\}\}\s*/i, '');
  if (order === 4 && instruction) notes.unshift(instruction);
  if (order === 5 && instruction) notes.unshift(instruction);

  const downloadPayloadId = order === 4 ? 'dsh-purge-pack' : order === 5 ? 'dsh-test-checklist' : '';
  const action = downloadPayloadId
    ? {
        type: 'download-then-prompt',
        target: 'dsh',
        payloadId: downloadPayloadId,
        prompt,
        sequence: [
          '在下载区点击下载按钮并选择保存位置（默认 Downloads）',
          '写盘后自动校验 SHA256，界面显示一致',
          '复制自动填入的真实 @路径',
          '点击「在 DSH 中发送」或手动粘贴到 DSH 会话'
        ]
      }
    : prompt
      ? { type: 'chat-prompt', target: 'dsh', prompt }
      : { type: 'manual', instruction };

  const step = {
    id: String(order).padStart(2, '0') + '-' + slugs[index],
    order,
    title,
    edition: ['free', 'pro'],
    action,
    promptRaw: prompt,
    expected,
    notes,
    video: '',
    videoChapter: { index: order, title }
  };
  if (order === 4) step.warning = '经实测，这一步带来的只有负收益，请勿执行。';
  return step;
});

const next = {
  manifestVersion: previous.manifestVersion || 1,
  tutorialVersion: '1.3.0',
  banner,
  title: '修电脑 安装与适配教程',
  subtitle: '从安装插件到全部条目注入通过',
  sourceRepo: previous.sourceRepo,
  packVersion: previous.packVersion,
  placeholderGuide: previous.placeholderGuide,
  steps,
  payloads: previous.payloads
};

fs.writeFileSync(outPath, JSON.stringify(next, null, 2) + '\n', 'utf8');
console.log('Wrote ' + outPath + ' (' + steps.length + ' steps, tutorialVersion ' + next.tutorialVersion + ')');
