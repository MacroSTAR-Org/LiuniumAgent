import { spawnSync } from 'node:child_process';
import { readdirSync, statSync } from 'node:fs';
import { join, resolve } from 'node:path';

function collectTests(dir: string): string[] {
  const out: string[] = [];
  for (const name of readdirSync(dir).sort()) {
    const full = join(dir, name);
    if (statSync(full).isDirectory()) {
      out.push(...collectTests(full));
    } else if (/\.test\.ts$/.test(name)) {
      out.push(full);
    }
  }
  return out;
}

const files = collectTests(resolve(import.meta.dirname, '..', 'src'));
let passedFiles = 0;
let failedFiles: string[] = [];
let totalPass = 0;
let totalFail = 0;

for (const file of files) {
  const rel = file.replace(`${resolve(import.meta.dirname, '..')}/`, '');
  // Bun 1.2.14 drops node:test registrations across multiple files in one invocation;
  // invoke each test file in its own process so every single suite executes.
  const res = spawnSync('bun', ['test', file], {
    encoding: 'utf8',
    env: process.env,
  });
  const combined = `${res.stdout ?? ''}${res.stderr ?? ''}`;
  const passMatch = combined.match(/\b(\d+)\s+pass\b/);
  const failMatch = combined.match(/\b(\d+)\s+fail\b/);
  const p = passMatch ? Number(passMatch[1]) : 0;
  const f = failMatch ? Number(failMatch[1]) : 0;
  totalPass += p;
  totalFail += f;
  if (res.status === 0 && p > 0 && f === 0) {
    passedFiles++;
    console.log(`PASS ${rel} (${p} tests)`);
  } else {
    failedFiles.push(rel);
    console.error(`FAIL ${rel} (status=${res.status}, pass=${p}, fail=${f})`);
    console.error(combined);
  }
}

console.log(`\nTinadecGateway summary: ${passedFiles}/${files.length} files passed, ${totalPass} pass, ${totalFail} fail`);
if (failedFiles.length > 0) {
  console.error(`Failed files: ${failedFiles.join(', ')}`);
  process.exit(1);
}
