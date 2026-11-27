// Run on a checkout of the pinned upstream release. Only read the BAT command lines.
import fs from 'node:fs';
import path from 'node:path';
import { createHash } from 'node:crypto';
import { fileURLToPath } from 'node:url';

const tag = '1.10.4';
const root = fileURLToPath(new URL('../', import.meta.url));
if (!process.argv[2]) throw new Error('Usage: node tools/import-flowseal.mjs <Flowseal 1.10.4 checkout>');
const upstream = path.resolve(process.argv[2]);
const profiles = fs.readdirSync(upstream).filter(name => /^general(?: \([A-Z0-9 ]+\))?\.bat$/.test(name)).sort();
if (profiles.length !== 22) throw new Error('Expected the 22 strategies from Flowseal ' + tag);
const engineFiles = new Set(['WinDivert.dll', 'WinDivert64.sys', 'cygwin1.dll']);
const lists = new Set();
const vocabulary = new Set();
const userLists = new Map([
  ['ipset-exclude-user.txt', '203.0.113.113/32\r\n'],
  ['list-general-user.txt', '# Never leave this file empty\r\ndomain.example.abc\r\n'],
  ['list-exclude-user.txt', 'domain.example.abc\r\n']
]);

function translate(arg) {
  let result = arg.replaceAll('%GameFilterTCP%', '{gameTcp}').replaceAll('%GameFilterUDP%', '{gameUdp}').replaceAll('^!', '!');
  result = result.replace(/"%(BIN|LISTS)%([\w.-]+)"/g, (_, dir, name) => {
    if (dir === 'BIN' && name.endsWith('.bin')) {
      engineFiles.add(name);
      return name;
    }
    if (dir !== 'LISTS' || !name.endsWith('.txt')) throw new Error('Unexpected resource: ' + name);
    lists.add(name);
    return userLists.has(name) || name === 'ipset-all.txt' ? '../configs/lists/' + name : name;
  });
  if (!/^--[a-z0-9-]+=[A-Za-z0-9_./{},=+!-]+$/.test(result)) throw new Error('Unmapped argument: ' + arg);
  vocabulary.add(result);
  return result;
}

for (const filename of profiles) {
  const bat = fs.readFileSync(path.join(upstream, filename), 'utf8');
  const logicalLines = bat.replace(/\^[ \t]*\r?\n/g, ' ').split(/\r?\n/);
  const commands = logicalLines.filter(line => /^start\s/i.test(line));
  if (commands.length !== 1 || !commands[0].includes('"%BIN%winws.exe" ')) throw new Error(filename);
  const raw = commands[0].split('"%BIN%winws.exe" ')[1].trim().split(/\s+/);
  const capture = [];
  const rules = [[]];
  for (const arg of raw) {
    if (arg === '--new') rules.push([]);
    else if (arg.startsWith('--wf-') && rules.length === 1 && rules[0].length === 0) capture.push(translate(arg));
    else rules.at(-1).push(translate(arg));
  }
  if (capture.length !== 2 || rules.some(rule => !rule.length)) throw new Error(filename);
  const methods = [...new Set(rules.flat().filter(arg => arg.startsWith('--dpi-desync=')).flatMap(arg => arg.split('=')[1].split(',')))];
  const summary = methods.join(' / ');
  const discouraged = bat.includes(':: NOT RECOMMENDED');
  const cfg = {
    strategy: 'flowseal',
    descriptionRu: discouraged ? 'Flowseal не рекомендует этот вариант' : summary,
    descriptionEn: discouraged ? 'Marked as not recommended by Flowseal' : summary,
    flowseal: { gameTcp: '12', gameUdp: '12', capture, rules }
  };
  const name = filename === 'general.bat' ? 'General (Original).cfg' : filename.replace(/^general/, 'General').replace(/\.bat$/, '.cfg');
  fs.writeFileSync(path.join(root, 'configs', name), JSON.stringify(cfg, null, 2) + '\n');
}

fs.mkdirSync(path.join(root, 'configs', 'lists'), { recursive: true });
for (const file of lists) {
  if (userLists.has(file)) {
    const target = path.join(root, 'configs', 'lists', file);
    if (!fs.existsSync(target)) fs.writeFileSync(target, userLists.get(file));
  } else {
    const target = path.join(root, file === 'ipset-all.txt' ? 'configs/lists' : 'engine', file);
    if (file !== 'ipset-all.txt' || !fs.existsSync(target)) fs.copyFileSync(path.join(upstream, 'lists', file), target);
  }
}
fs.copyFileSync(path.join(upstream, 'lists', 'ipset-all.txt.backup'), path.join(root, 'engine', 'ipset-all.txt.backup'));

const sha256 = bytes => createHash('sha256').update(bytes).digest('hex').toUpperCase();
const integrity = new Map();
const relayEngine = path.join(root, 'engine', 'Relay.exe');
if (fs.existsSync(relayEngine)) integrity.set('Relay.exe', sha256(fs.readFileSync(relayEngine)));
for (const file of engineFiles) {
  const bytes = fs.readFileSync(path.join(upstream, 'bin', file));
  const target = path.join(root, 'engine', file);
  if (file.endsWith('.bin')) fs.writeFileSync(target, bytes);
  else if (!fs.readFileSync(target).equals(bytes)) throw new Error('Engine version mismatch: ' + file);
  integrity.set(file, sha256(bytes));
}
for (const file of [...lists].filter(f => !userLists.has(f) && f !== 'ipset-all.txt').concat('ipset-all.txt.backup'))
  integrity.set(file, sha256(fs.readFileSync(path.join(root, 'engine', file))));
fs.writeFileSync(path.join(root, 'src/Relay/engine.sha256'), [...integrity.keys()].sort().map(f => integrity.get(f) + ' ' + f).join('\n') + '\n');
fs.writeFileSync(path.join(root, 'src/Relay/Flowseal.options'), [...vocabulary].sort().join('\n') + '\n');
console.log(`Flowseal ${tag}: ${profiles.length} profiles, ${engineFiles.size} native files and packet samples, ${lists.size} active lists.`);
