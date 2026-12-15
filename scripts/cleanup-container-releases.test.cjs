const { test } = require('node:test');
const assert = require('node:assert/strict');
const { selectReleases, planImages, run } = require('./cleanup-container-releases.cjs');
const digest = n => `sha256:${n.toString(16).padStart(64, '0')}`;
const version = (n, tags) => ({ id: n, name: digest(n), created_at: new Date(2026, 0, n).toISOString(), metadata: { container: { tags } } });
const leaf = { schemaVersion: 2, config: {}, layers: [] };
const releases = Array.from({ length: 8 }, (_, n) => ({ id: n + 1, tag_name: `v1.0.${n + 1}`, draft: false, assets: [], published_at: new Date(2026, 0, n + 1).toISOString() }));

test('retains five by publication date, preserves current rerun and drafts', () => {
  const plan = selectReleases([...releases, { id: 99, draft: true }], 8);
  assert.deepEqual(plan.retained.map(r => r.id), [8, 7, 6, 5, 4]);
  assert.deepEqual(plan.remove.map(r => r.id), [3, 2, 1]);
  assert.deepEqual(selectReleases(releases, 1).retained.map(r => r.id), [1, 8, 7, 6, 5]);
  assert.throws(() => selectReleases(releases, 99), /Current release/);
});

test('protects last, retained releases, shared children and attestations; deletes orphan manifests', async () => {
  const roots = releases.map(r => version(r.id, [r.tag_name.slice(1), `build-${r.id}`, ...(r.id === 8 ? ['last'] : [])]));
  const versions = [...roots, version(90, []), version(91, []), version(92, []), version(93, [])];
  const inspect = async hash => hash === digest(8) ? { schemaVersion: 2, manifests: [{ digest: digest(90) }, { digest: digest(91) }] }
    : hash === digest(7) ? { schemaVersion: 2, manifests: [{ digest: digest(90) }, { digest: digest(92) }] } : leaf;
  const plan = await planImages(versions, ['v1.0.8', 'v1.0.7', 'v1.0.6', 'v1.0.5', 'v1.0.4'], inspect, '1.0.8');
  assert.deepEqual(plan.remove.map(v => v.id), [1, 2, 3, 93]);
  assert.equal(plan.retained.length, 5);
  assert.ok(plan.protectedDigests.includes(digest(91)));
});

test('fails closed for missing last, missing retained versions or inspection errors', async () => {
  await assert.rejects(planImages([version(1, ['1.0.1'])], [], async () => leaf, '1.0.1'), /last/);
  await assert.rejects(planImages([version(1, ['1.0.1', 'last'])], ['v9.0.0'], async () => leaf, '1.0.1'), /missing/);
  await assert.rejects(planImages([version(1, ['1.0.1', 'last'])], [], async () => { throw new Error('offline'); }, '1.0.1'), /offline/);
});

test('dry run is read-only; all eight plans must pass before delete; scoped API calls only', async () => {
  const saved = process.env.IMAGE_VERSION;
  process.env.IMAGE_VERSION = '1.0.8';
  try {
    const deletions = [];
    let breakLastPackage = false;
    const github = {
      rest: {
        repos: { listReleases: 'releases', deleteRelease: async args => deletions.push(`release:${args.release_id}`) },
        users: { getByUsername: async () => ({ data: { type: 'User' } }) }
      },
      paginate: async route => route === 'releases' ? releases : (breakLastPackage && route.includes('gl200') ? [] : releases.map(r => version(r.id, [r.tag_name.slice(1), ...(r.id === 8 ? ['last'] : [])]))),
      request: async route => route.startsWith('GET ')
        ? { data: { created_at: new Date(2026, 0, 1).toISOString() } } : deletions.push(route)
    };
    const args = { github, context: { repo: { owner: 'example', repo: 'tracknet' }, payload: { release: { id: 8 } } }, core: { info() {} }, inspect: async () => leaf };
    await run(args);
    assert.equal(deletions.length, 0);
    breakLastPackage = true;
    await assert.rejects(run({ ...args, dryRun: false }), /Empty package/);
    assert.equal(deletions.length, 0);
    breakLastPackage = false;
    await run({ ...args, dryRun: false });
    assert.equal(deletions.length, 3 + 8 * 3);
    assert.deepEqual(deletions.slice(0, 3), ['release:3', 'release:2', 'release:1']);
    assert.ok(deletions.slice(3).every(route => /^DELETE \/users\/example\/packages\/container\/tracknet%2F(api|frontend|vitex-proto2|vitex-legacy|teltonika|gl200|itrack-a1|automate)\/versions\/[123]$/.test(route)));
    // Manual publication without a Release reserves a slot for last and retains
    // four Release versions, staying within five without dangling Release links.
    process.env.IMAGE_VERSION = '1.0.9';
    github.paginate = async route => route === 'releases' ? releases : [
      ...releases.map(r => version(r.id, [r.tag_name.slice(1)])), version(9, ['1.0.9', 'last'])
    ];
    const manual = await run({ ...args, context: { ...args.context, payload: {} } });
    assert.equal(manual.releasePlan.retained.length, 4);
    assert.deepEqual(manual.plans[0].retained, [9, 8, 7, 6, 5]);
    // First Automate release must not require this image in older seven-image releases.
    const existingPaginate = github.paginate;
    github.paginate = async route => route.includes('automate') ? [version(9, ['1.0.9', 'last'])] : existingPaginate(route);
    github.request = async route => route.startsWith('GET ')
      ? { data: { created_at: new Date(2026, 0, 9).toISOString() } } : deletions.push(route);
    const firstAutomate = await run({ ...args, context: { ...args.context, payload: {} } });
    assert.deepEqual(firstAutomate.plans.find(p => p.service === 'automate').retained, [9]);
    // A missing image for a release after package creation still blocks all deletion.
    github.request = async () => ({ data: { created_at: new Date(2026, 0, 6).toISOString() } });
    await assert.rejects(run({ ...args, context: { ...args.context, payload: {} } }), /missing or ambiguous/);
  } finally {
    if (saved === undefined) delete process.env.IMAGE_VERSION; else process.env.IMAGE_VERSION = saved;
  }
});

test('failed release with no images does not block cleanup; partial or previously published images stay protected', async () => {
  const saved = process.env.IMAGE_VERSION;
  process.env.IMAGE_VERSION = '1.0.8';
  try {
    let assets = [];
    let partial = false;
    let ambiguous = false;
    let missingInventory = false;
    const deletions = [];
    const github = {
      rest: {
        repos: { listReleases: 'releases', deleteRelease: async args => deletions.push(`release:${args.release_id}`) },
        users: { getByUsername: async () => ({ data: { type: 'User' } }) }
      },
      paginate: async route => {
        if (route === 'releases') return releases.map(r => r.id === 7 ? { ...r, assets: missingInventory ? undefined : assets } : r);
        const versions = releases.filter(r => r.id !== 7 || (partial && route.includes('frontend')))
          .map(r => version(r.id, [r.tag_name.slice(1), ...(r.id === 8 ? ['last'] : [])]));
        if (ambiguous) versions.push(version(20, ['1.0.8']));
        return versions;
      },
      request: async route => route.startsWith('GET ')
        ? { data: { created_at: new Date(2026, 0, 1).toISOString() } } : deletions.push(route)
    };
    const args = { github, context: { repo: { owner: 'example', repo: 'tracknet' }, payload: { release: { id: 8 } } }, core: { info() {} }, inspect: async () => leaf };
    const preview = await run(args);
    assert.equal(deletions.length, 0);
    assert.deepEqual(preview.releasePlan.retained.map(r => r.id), [8, 7, 6, 5, 4]);
    assert.ok(preview.plans.every(p => p.retained.length === 5 && p.retained.includes(8)));
    await run({ ...args, dryRun: false });
    assert.ok(deletions.length > 0);
    deletions.length = 0;
    // A tag in even one package means partial publication, not a failed restore.
    partial = true;
    await assert.rejects(run({ ...args, dryRun: false }), /missing or ambiguous/);
    partial = false;
    // A published manifest must never silently lose its images.
    for (const name of ['images.json', 'images.env', 'images.sha256']) {
      assets = [{ name }];
      await assert.rejects(run({ ...args, dryRun: false }), /missing or ambiguous/);
    }
    assets = [];
    ambiguous = true;
    await assert.rejects(run({ ...args, dryRun: false }), /missing or ambiguous/);
    ambiguous = false;
    missingInventory = true;
    await assert.rejects(run({ ...args, dryRun: false }), /asset inventory/);
    assert.equal(deletions.length, 0);
  } finally {
    if (saved === undefined) delete process.env.IMAGE_VERSION; else process.env.IMAGE_VERSION = saved;
  }
});
