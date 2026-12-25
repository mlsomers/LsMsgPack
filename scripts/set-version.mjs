#!/usr/bin/env node
// Sets the version everywhere it is written. Commit and push the result, then publish from TeamCity: it publishes the version that is in git.
//   node scripts/set-version.mjs [version]   e.g. 2026.12.25.2 (default: today, the build number +1 when the current version is already from today)
// The packages and tools get this version: CommonAssemblyInfo.cs, the manifest of the Visual Studio plugin, the MCP server's server.json and
// the npm client (2026.12.2502: npm takes three numbers).
// The VS Code extension takes three numbers too, in its own order: the date of this version (2026.12.25), or its last number +1 when it is
// already there. "## Unreleased" in its CHANGELOG.md becomes the section of that version.
import { readFileSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..');
const given = process.argv[2];
const now = new Date();
const today = [now.getFullYear(), now.getMonth() + 1, now.getDate()];

// latin1 keeps every byte (BOM, line ends) that is not replaced; the versions are ASCII
function update(file, patterns, version) {
  const path = join(root, file);
  let text = readFileSync(path, 'latin1');
  let count = 0;
  for (const pattern of patterns)
    text = text.replace(pattern, () => { count++; return version; });
  if (count === 0)
    throw new Error('No version found in ' + file);
  writeFileSync(path, text, 'latin1');
  console.log(`  ${file}: ${count} replaced`);
}

// package.json has the version once; package-lock.json for the lock and for the package itself, before any dependency
function updatePackage(folder, version) {
  update(folder + '/package.json', [/(?<=^  "version": ")[^"]+/m], version);
  update(folder + '/package-lock.json', [/(?<=^  "version": ")[^"]+/m, /(?<=^    "": \{[^{}]*"version": ")[^"]+/m], version);
}

const old = /(?<=AssemblyVersion\(")[\d.]+/.exec(readFileSync(join(root, 'CommonAssemblyInfo.cs'), 'latin1'))[0];
const parts = old.split('.').map(Number);
const build = today.every((n, i) => n === parts[i]) ? parts[3] + 1 : 1;
const version = given ?? [...today, build].join('.');
// Checked before anything is written
if (process.argv.length > 3 || !/^\d+\.\d+\.\d+\.\d+$/.test(version))
  throw new Error('Expected one version of four numbers (yyyy.M.d.build): ' + process.argv.slice(2).join(' '));
const v = version.split('.').map(Number);
if (v[3] > 99)
  throw new Error('Build number above 99: npm cannot keep the order');

const oldExtension = JSON.parse(readFileSync(join(root, 'LsMsgPackVsCode/package.json'), 'utf8')).version;
const e = oldExtension.split('.').map(Number);
const newer = v[0] - e[0] || v[1] - e[1] || v[2] - e[2];
const extension = (newer > 0 ? v.slice(0, 3) : [e[0], e[1], e[2] + 1]).join('.');

update('CommonAssemblyInfo.cs', [/(?<=Assembly(?:File)?Version\(")[\d.]+/g], version);
update('LsMsgPackVisualStudioPlugin/Package/source.extension.vsixmanifest', [/(?<=<Identity [^>]*Version=")[\d.]+/g, /(?<=, Version=)[\d.]+(?=, Culture=neutral)/g], version);
update('LsMsgPackMcpServer/server.json', [/(?<="version"\s*:\s*")[^"]*/g], version);
updatePackage('clients/typescript', `${v[0]}.${v[1]}.${v[2] * 100 + v[3]}`);
updatePackage('LsMsgPackVsCode', extension);

const changelog = join(root, 'LsMsgPackVsCode/CHANGELOG.md');
const text = readFileSync(changelog, 'latin1');
const changed = text.replace(/^##[ \t]+Unreleased[ \t]*(?=\r?$)/im, '## ' + extension);
if (changed !== text)
  writeFileSync(changelog, changed, 'latin1');

console.log(`Packages and tools: ${old} -> ${version}`);
console.log(`VS Code extension: ${oldExtension} -> ${extension}`);
if (!changed.split(/\r?\n/).some(line => line.trimEnd() === '## ' + extension))
  console.log(`WARNING: LsMsgPackVsCode/CHANGELOG.md has no "## Unreleased" section to name ${extension}: add its changes before publishing the extension.`);
