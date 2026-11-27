import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const PROJECT_ROOT = path.resolve(__dirname, '..');

const OWNER = 'mrzaknafein';
const REPO = 'SCT-Makro';
const BRANCH = 'main';

// Tracked files uploaded atomically to GitHub (NEVER any .exe!)
const TRACKED_FILES = [
  'SCTMakro.cs',
  'app.manifest',
  'version.json',
  'build.ps1',
  'build.bat',
  'test_verify.ps1',
  'RULES.md',
  'README.md',
  '.gitignore',
  'assets/app.ico',
  'assets/logo.png',
  'scripts/push-github.mjs',
  'scripts/apply_logo.py',
];

const HASHED_UPDATE_FILES = [
  'SCTMakro.cs',
  'app.manifest',
  'assets/app.ico',
  'assets/logo.png',
];

function loadToken() {
  if (process.env.SCT_GITHUB_TOKEN) return process.env.SCT_GITHUB_TOKEN.trim();
  if (process.env.GITHUB_TOKEN) return process.env.GITHUB_TOKEN.trim();
  const extPath = 'C:\\Users\\Çağatay\\.gemini\\config\\sct_github_token.txt';
  if (fs.existsSync(extPath)) {
    return fs.readFileSync(extPath, 'utf8').trim();
  }
  throw new Error('GitHub token not found. Set SCT_GITHUB_TOKEN or place token in C:\\Users\\Çağatay\\.gemini\\config\\sct_github_token.txt');
}

function sha256File(relPath) {
  const buf = fs.readFileSync(path.join(PROJECT_ROOT, relPath));
  return crypto.createHash('sha256').update(buf).digest('hex');
}

function syncVersionJson(notesOverride) {
  const csPath = path.join(PROJECT_ROOT, 'SCTMakro.cs');
  const csText = fs.readFileSync(csPath, 'utf8');
  const verMatch = csText.match(/APP_VERSION\s*=\s*"([^"]+)"/);
  const buildMatch = csText.match(/APP_BUILD_ID\s*=\s*"([^"]+)"/);
  if (!verMatch || !buildMatch) {
    throw new Error('Could not extract APP_VERSION / APP_BUILD_ID from SCTMakro.cs');
  }

  const version = verMatch[1];
  const buildId = buildMatch[1];
  const versionPath = path.join(PROJECT_ROOT, 'version.json');
  let prev = {};
  if (fs.existsSync(versionPath)) {
    try { prev = JSON.parse(fs.readFileSync(versionPath, 'utf8')); } catch {}
  }

  const hashes = {};
  for (const rel of HASHED_UPDATE_FILES) {
    const full = path.join(PROJECT_ROOT, rel);
    if (!fs.existsSync(full)) {
      throw new Error(`Required update file missing: ${rel}`);
    }
    hashes[rel] = sha256File(rel);
  }

  const manifest = {
    version,
    buildId,
    releaseDate: new Date().toISOString().slice(0, 10),
    notes: notesOverride || prev.notes || 'İlk sürüm: Yüksek hassasiyetli 1ms auto-clicker/tuş makrosu, Toggle/Hold, Jitter ve GitHub csc.exe öz-güncelleme.',
    hashes,
  };

  fs.writeFileSync(versionPath, JSON.stringify(manifest, null, 2) + '\n', 'utf8');
  console.log(`[SYNC] version.json -> v${version} (${buildId})`);
  return manifest;
}

async function ghApi(token, method, apiPath, body = null) {
  const url = `https://api.github.com${apiPath}`;
  const res = await fetch(url, {
    method,
    headers: {
      'Authorization': `Bearer ${token}`,
      'Accept': 'application/vnd.github+json',
      'User-Agent': 'SCTMakro-Publisher/1.0',
      'X-GitHub-Api-Version': '2022-11-28',
      ...(body ? { 'Content-Type': 'application/json' } : {}),
    },
    body: body ? JSON.stringify(body) : undefined,
  });
  const text = await res.text();
  let json = {};
  try { json = text ? JSON.parse(text) : {}; } catch { json = { raw: text }; }
  return { ok: res.ok, status: res.status, data: json };
}

async function ensureRepoExists(token) {
  const check = await ghApi(token, 'GET', `/repos/${OWNER}/${REPO}`);
  if (check.ok) {
    console.log(`[REPO] Exists: https://github.com/${OWNER}/${REPO}`);
    return false;
  }
  if (check.status !== 404) {
    throw new Error(`GitHub repo check failed (${check.status}): ${check.data.message || JSON.stringify(check.data)}`);
  }

  console.log(`[REPO] Creating public repository ${OWNER}/${REPO}...`);
  const created = await ghApi(token, 'POST', '/user/repos', {
    name: REPO,
    description: 'SCT Makro — Yüksek hassasiyetli Windows Auto-Clicker & Tuş Makrosu (C# 5.0 tek .exe + GitHub csc.exe otomatik güncelleme)',
    private: false,
    auto_init: true,
    has_issues: true,
  });
  if (!created.ok) {
    throw new Error(`Repo creation failed (${created.status}): ${created.data.message || JSON.stringify(created.data)}`);
  }
  console.log(`[REPO] Created: ${created.data.html_url}`);
  // Wait briefly for initial main branch initialization
  await new Promise((r) => setTimeout(r, 2000));
  return true;
}

async function pushAtomicCommit(token, commitMessage) {
  // Include optional assets/logo.svg if present (vector choice)
  const filesToPush = [...TRACKED_FILES];
  if (fs.existsSync(path.join(PROJECT_ROOT, 'assets/logo.svg'))) {
    filesToPush.push('assets/logo.svg');
  }

  // Hard invariant guard: NEVER upload .exe or token files
  for (const rel of filesToPush) {
    if (rel.toLowerCase().endsWith('.exe') || rel.toLowerCase().includes('token')) {
      throw new Error(`FORBIDDEN UPLOAD BLOCKED: ${rel}`);
    }
    const full = path.join(PROJECT_ROOT, rel);
    if (!fs.existsSync(full)) {
      throw new Error(`Missing tracked file: ${rel}`);
    }
  }

  // Get current HEAD ref
  const refRes = await ghApi(token, 'GET', `/repos/${OWNER}/${REPO}/git/ref/heads/${BRANCH}`);
  if (!refRes.ok) {
    throw new Error(`Failed reading ref heads/${BRANCH} (${refRes.status}): ${refRes.data.message}`);
  }
  const parentCommitSha = refRes.data.object.sha;

  const commitRes = await ghApi(token, 'GET', `/repos/${OWNER}/${REPO}/git/commits/${parentCommitSha}`);
  if (!commitRes.ok) {
    throw new Error(`Failed reading parent commit (${commitRes.status}): ${commitRes.data.message}`);
  }
  const baseTreeSha = commitRes.data.tree.sha;

  // Create blobs for all tracked files
  const treeItems = [];
  for (const rel of filesToPush) {
    const buf = fs.readFileSync(path.join(PROJECT_ROOT, rel));
    const blobRes = await ghApi(token, 'POST', `/repos/${OWNER}/${REPO}/git/blobs`, {
      content: buf.toString('base64'),
      encoding: 'base64',
    });
    if (!blobRes.ok) {
      throw new Error(`Blob upload failed for ${rel} (${blobRes.status}): ${blobRes.data.message}`);
    }
    treeItems.push({
      path: rel.replace(/\\/g, '/'),
      mode: '100644',
      type: 'blob',
      sha: blobRes.data.sha,
    });
    console.log(`  [BLOB] ${rel} (${buf.length} bytes)`);
  }

  const newTreeRes = await ghApi(token, 'POST', `/repos/${OWNER}/${REPO}/git/trees`, {
    base_tree: baseTreeSha,
    tree: treeItems,
  });
  if (!newTreeRes.ok) {
    throw new Error(`Tree creation failed (${newTreeRes.status}): ${newTreeRes.data.message}`);
  }

  const newCommitRes = await ghApi(token, 'POST', `/repos/${OWNER}/${REPO}/git/commits`, {
    message: commitMessage,
    tree: newTreeRes.data.sha,
    parents: [parentCommitSha],
  });
  if (!newCommitRes.ok) {
    throw new Error(`Commit creation failed (${newCommitRes.status}): ${newCommitRes.data.message}`);
  }

  const updateRefRes = await ghApi(token, 'PATCH', `/repos/${OWNER}/${REPO}/git/refs/heads/${BRANCH}`, {
    sha: newCommitRes.data.sha,
    force: false,
  });
  if (!updateRefRes.ok) {
    throw new Error(`Ref update failed (${updateRefRes.status}): ${updateRefRes.data.message}`);
  }

  console.log(`[PUSH OK] ${OWNER}/${REPO}@${BRANCH} -> ${newCommitRes.data.sha.slice(0, 7)}`);
  console.log(`[RAW MANIFEST] https://raw.githubusercontent.com/${OWNER}/${REPO}/${BRANCH}/version.json`);
}

async function main() {
  const args = process.argv.slice(2);
  const dryRun = args.includes('--dry-run');
  const notesIdx = args.indexOf('--notes');
  const notesOverride = notesIdx >= 0 ? args[notesIdx + 1] : null;
  const msgIdx = args.indexOf('--message');
  const manifest = syncVersionJson(notesOverride);

  if (dryRun) {
    console.log('[DRY RUN] version.json synced and invariants checked. Skipping network push.');
    return;
  }

  const token = loadToken();
  await ensureRepoExists(token);
  const commitMsg = msgIdx >= 0 ? args[msgIdx + 1] : `release: SCT Makro v${manifest.version} (${manifest.buildId})`;
  await pushAtomicCommit(token, commitMsg);
}

main().catch((err) => {
  console.error('[PUSH ERROR]', err.message);
  process.exit(1);
});
