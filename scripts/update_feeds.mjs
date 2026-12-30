// Makes the two files that installed copies of Benson read to find a new release:
//   appcast.xml         the Mac app (Sparkle)
//   benson-update.json  the Windows and Linux apps
// Both are signed with the same Ed25519 key, and so is the Mac archive. See docs/auto-updates.md.
// Needs only Node, so it runs on any system.
//
//   node scripts/update_feeds.mjs check-key
//       Is the key in BENSON_UPDATE_PRIVATE_KEY the one Resources/update-public-key.txt belongs to?
//   node scripts/update_feeds.mjs public-key
//       Prints the public half of BENSON_UPDATE_PRIVATE_KEY (for the throwaway keys that tests and dry runs use).
//   node scripts/update_feeds.mjs check-notes --version 0.6.0
//       Does Resources/Shared/whats-new.json say what this version brings, for every system?
//   node scripts/update_feeds.mjs make --version 0.6.0 --archives <folder> --download-url <url> --out <folder>
//       Every file is checked against the public key again before this succeeds.
//
// Options: --public-key-file <file>, --bundle-id <id>, --notes <file>, and --dry-run, which lets the Mac app carry
// another key and the notes be about another version (a dry run of the release signs with a throwaway key). The private
// key is only ever read from the environment, and is never printed or written to a file.

import { execFileSync } from 'node:child_process';
import { createHash, createPrivateKey, createPublicKey, sign, verify } from 'node:crypto';
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

const [command, ...options] = process.argv.slice(2);

function option(name, fallback) {
  const at = options.indexOf(`--${name}`);
  if (at >= 0 && at + 1 < options.length) return options[at + 1];
  if (fallback === undefined) throw new Error(`Missing --${name}.`);
  return fallback;
}

// Keys: 32 bytes in base64, as Sparkle's generate_keys writes them.

const isKey = (text) => /^[A-Za-z0-9+/]{43}=$/.test(text);
const importPublic = (text) =>
  createPublicKey({ key: Buffer.concat([Buffer.from('302a300506032b6570032100', 'hex'), Buffer.from(text, 'base64')]), format: 'der', type: 'spki' });

function privateKey() {
  const text = (process.env.BENSON_UPDATE_PRIVATE_KEY ?? '').trim();
  if (!text) {
    throw new Error('The secret BENSON_UPDATE_PRIVATE_KEY is not set. A release without it could never reach anyone automatically. Follow docs/auto-updates.md.');
  }
  if (!isKey(text)) {
    throw new Error("BENSON_UPDATE_PRIVATE_KEY is not a private key from Sparkle's generate_keys (32 bytes in base64). Export it again: docs/auto-updates.md.");
  }
  return createPrivateKey({ key: Buffer.concat([Buffer.from('302e020100300506032b657004220420', 'hex'), Buffer.from(text, 'base64')]), format: 'der', type: 'pkcs8' });
}

const publicHalf = (secret) => createPublicKey(secret).export({ format: 'der', type: 'spki' }).subarray(-32).toString('base64');

function publicKey() {
  const path = option('public-key-file', 'Resources/update-public-key.txt');
  const text = readFileSync(path, 'utf8').split('\n').map((line) => line.trim()).find((line) => line && !line.startsWith('#'));
  if (!text) throw new Error(`${path} has no public key yet. Benson cannot be released until it does. Follow docs/auto-updates.md.`);
  if (!isKey(text)) throw new Error(`${path} does not hold a public key as generate_keys prints it (44 characters of base64).`);
  return text;
}

function matchingKeys() {
  const [secret, known] = [privateKey(), publicKey()];
  if (publicHalf(secret) !== known) {
    throw new Error(`BENSON_UPDATE_PRIVATE_KEY and the public key in the repository are not a pair. Every installed copy would refuse this release. Its public half is ${publicHalf(secret)}.`);
  }
  return [secret, known];
}

/** What this version brings, for the card that installed copies show. */
function notes(version) {
  const path = option('notes', 'Resources/Shared/whats-new.json');
  const file = JSON.parse(readFileSync(path, 'utf8'));
  const wrong = file.version === version ? [] : [`it is about ${file.version}`];
  const isLine = (text) => typeof text === 'string' && text.trim() && text.length <= 120;
  const systems = ['mac', 'windows', 'linux'];
  for (const system of systems) {
    const lines = file[system];
    const own = Array.isArray(lines) && lines.at(-1) === 'And more' ? lines.slice(0, -1) : lines;
    if (!Array.isArray(own) || own.length < 1 || own.length > 7 || !own.every(isLine)) wrong.push(`${system} needs one to seven lines of at most 120 letters, and may end with "And more"`);
  }
  if (file.important && !isLine(file.important)) wrong.push('the reason has more than 120 letters');
  if (wrong.length) {
    const text = `${path} does not say what is new in ${version}: ${wrong.join(', ')}.`;
    if (!options.includes('--dry-run')) throw new Error(text);
    console.log(`warning: ${text}`);
  }
  return Object.fromEntries(['important', ...systems].filter((key) => file[key]?.length).map((key) => [key, file[key]]));
}

function archive(folder, name) {
  const data = readFileSync(join(folder, name));
  if (!data.length) throw new Error(`${name} is empty.`);
  return { name, data, sha256: createHash('sha256').update(data).digest('hex') };
}

/** The signed part of a feed and its signature, read back the way Sparkle does. */
function signedPart(feed) {
  const start = feed.lastIndexOf('<!-- sparkle-signatures:');
  const line = start < 0 ? undefined : feed.subarray(start).toString().match(/^edSignature: (\S+)$/m);
  if (!line) throw new Error('The feed has no signature.');
  return [feed.subarray(0, start), Buffer.from(line[1], 'base64')];
}

function make() {
  const [secret, known] = matchingKeys();
  const version = option('version');
  if (!/^\d+\.\d+(\.\d+)?$/.test(version)) throw new Error(`${version} is not a release version such as 0.6.0.`);
  const [folder, out, base] = [option('archives'), option('out'), option('download-url')];
  const bundleID = option('bundle-id', 'com.kenveroworks.benson');
  mkdirSync(out, { recursive: true });

  // The Mac app.
  const mac = archive(folder, `Benson-v${version}-macos-arm64.zip`);
  const plist = execFileSync('unzip', ['-p', join(folder, mac.name), 'Benson.app/Contents/Info.plist']).toString();
  const info = Object.fromEntries([...plist.matchAll(/<key>([^<]*)<\/key>\s*<string>([^<]*)<\/string>/g)].map((match) => [match[1], match[2]]));
  const expected = { CFBundleVersion: version, CFBundleShortVersionString: version, CFBundleIdentifier: bundleID, SUPublicEDKey: known };
  if (options.includes('--dry-run')) delete expected.SUPublicEDKey;
  for (const [key, value] of Object.entries(expected)) {
    if (info[key] !== value) throw new Error(`The Mac app in ${mac.name} has ${key} ${info[key] ?? 'missing'} instead of ${value}, so it could not update itself.`);
  }
  if (!info.LSMinimumSystemVersion) throw new Error(`The Mac app in ${mac.name} does not say which macOS it needs.`);
  const macSignature = sign(null, mac.data, secret);
  const feed = Buffer.from(`<?xml version="1.0" encoding="utf-8"?>
<rss version="2.0" xmlns:sparkle="http://www.andymatuschak.org/xml-namespaces/sparkle">
  <channel>
    <title>Benson</title>
    <sparkle:bundleIdentifier>${bundleID}</sparkle:bundleIdentifier>
    <item>
      <title>Benson ${version}</title>
      <pubDate>${new Date().toUTCString().replace('GMT', '+0000')}</pubDate>
      <sparkle:version>${version}</sparkle:version>
      <sparkle:shortVersionString>${version}</sparkle:shortVersionString>
      <sparkle:minimumSystemVersion>${info.LSMinimumSystemVersion}</sparkle:minimumSystemVersion>
      <sparkle:hardwareRequirements>arm64</sparkle:hardwareRequirements>
      <enclosure url="${base}/${mac.name}" length="${mac.data.length}" type="application/octet-stream" sparkle:edSignature="${macSignature.toString('base64')}"/>
    </item>
  </channel>
</rss>
`);
  // The same lines that Sparkle's sign_update adds.
  const feedPath = join(out, 'appcast.xml');
  writeFileSync(feedPath, Buffer.concat([feed, Buffer.from(`<!-- sparkle-signatures:\nedSignature: ${sign(null, feed, secret).toString('base64')}\nlength: ${feed.length}\n-->\n`)]));

  // The Windows and Linux apps.
  const files = ['win-x64.zip', 'win-arm64.zip', 'linux-x64.tar.gz', 'linux-arm64.tar.gz'].map((ending) => {
    const { name, data, sha256 } = archive(folder, `Benson-v${version}-${ending}`);
    return { name, platform: ending.slice(0, ending.indexOf('.')), sha256, size: data.length, url: `${base}/${name}` };
  });
  const manifest = Buffer.from(JSON.stringify({ files, format: 1, notes: notes(version), product: 'Benson', version }));
  const manifestPath = join(out, 'benson-update.json');
  writeFileSync(manifestPath, JSON.stringify({ manifest: manifest.toString('base64'), signature: sign(null, manifest, secret).toString('base64') }));

  // Read everything back, and check it with nothing but the public key that installed copies have.
  const reader = importPublic(known);
  const written = JSON.parse(readFileSync(manifestPath, 'utf8'));
  const [signedFeed, feedSignature] = signedPart(readFileSync(feedPath));
  if (!verify(null, mac.data, reader, macSignature)
    || !verify(null, signedFeed, reader, feedSignature)
    || !verify(null, Buffer.from(written.manifest, 'base64'), reader, Buffer.from(written.signature, 'base64'))) {
    throw new Error('A signature did not check out against the public key. Nothing was published.');
  }
  console.log(`Signed appcast.xml and benson-update.json for ${version}, and checked them against the public key.`);
}

try {
  if (command === 'check-key') {
    matchingKeys();
    console.log('The update key and the public key in the repository are a pair.');
  } else if (command === 'public-key') console.log(publicHalf(privateKey()));
  else if (command === 'check-notes') {
    notes(option('version'));
    console.log('The notes are about this version, and there are some for every system.');
  } else if (command === 'make') make();
  else throw new Error('Use check-key, public-key, check-notes or make (see the top of this file).');
} catch (error) {
  // GitHub shows a line that starts with ::error:: on the run's page.
  console.log(`${process.env.GITHUB_ACTIONS === 'true' ? '::error::' : 'error: '}${error.message}`);
  process.exit(1);
}
