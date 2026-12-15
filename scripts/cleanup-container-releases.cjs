// Used by actions/github-script. Plan every package before deleting anything.
const { execFileSync } = require('node:child_process');
const services = ['api', 'frontend', 'vitex-proto2', 'vitex-legacy', 'teltonika', 'gl200', 'itrack-a1', 'automate'];
const digestPattern = /^sha256:[a-f0-9]{64}$/;
const versionPattern = /^v?\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$/;
const tagsOf = version => version.metadata?.container?.tags ?? [];

function newest(items, field) {
  for (const item of items) {
    if (!Number.isFinite(Date.parse(item[field]))) throw new Error(`Invalid ${field} for ${item.id}`);
  }
  return [...items].sort((a, b) => Date.parse(b[field]) - Date.parse(a[field]) || b.id - a.id);
}

function selectReleases(releases, currentId, keep = 5) {
  // Drafts are not published versions and never deleted by this workflow.
  const published = newest(releases.filter(r => !r.draft), 'published_at');
  const current = published.find(r => r.id === currentId);
  if (currentId && !current) throw new Error('Current release is missing; refusing cleanup.');
  const retained = (current ? [current, ...published.filter(r => r !== current)] : published).slice(0, keep);
  return { retained, remove: published.filter(r => !retained.includes(r)) };
}

async function planImages(versions, releaseTags, inspect, currentVersion, keep = 5) {
  if (!versions.length) throw new Error('Empty package; refusing cleanup.');
  const byDigest = new Map();
  for (const version of versions) {
    if (!digestPattern.test(version.name) || byDigest.has(version.name)) throw new Error('Invalid or duplicate image digest.');
    byDigest.set(version.name, version);
  }
  const roots = newest(versions.filter(v => tagsOf(v).length), 'created_at');
  const last = roots.filter(v => tagsOf(v).includes('last'));
  if (last.length !== 1 || !tagsOf(last[0]).includes(currentVersion)) {
    throw new Error('last does not identify the current complete build; refusing cleanup.');
  }
  const requiredTags = [...new Set(releaseTags.filter(t => versionPattern.test(t)).map(t => t.replace(/^v/, '')))];
  const required = new Set([last[0]]);
  for (const tag of requiredTags) {
    const matches = roots.filter(v => tagsOf(v).includes(tag));
    if (matches.length !== 1) throw new Error(`Retained release image is missing or ambiguous: ${tag}`);
    required.add(matches[0]);
  }
  if (required.size > keep) throw new Error('More than five protected image versions; refusing to break retained releases.');
  const retained = [...required, ...roots.filter(v => !required.has(v))].slice(0, keep);
  const protectedDigests = new Set();
  async function protect(digest) {
    if (protectedDigests.has(digest)) return;
    if (!digestPattern.test(digest)) throw new Error('Invalid child manifest digest.');
    protectedDigests.add(digest);
    const manifest = await inspect(digest);
    if (manifest.schemaVersion !== 2) throw new Error('Unsupported image manifest.');
    // Buildx provenance/attestations and platform images are child manifests,
    // often untagged GHCR versions. Keep them while any retained index uses them.
    if (Array.isArray(manifest.manifests)) {
      for (const child of manifest.manifests) await protect(child.digest);
    } else if (!manifest.config || !Array.isArray(manifest.layers)) {
      throw new Error('Unrecognized image manifest; refusing cleanup.');
    }
  }
  for (const root of retained) await protect(root.name);
  return {
    retained: retained.map(v => v.id),
    remove: versions.filter(v => !protectedDigests.has(v.name)),
    protectedDigests: [...protectedDigests]
  };
}

async function run({ github, context, core, dryRun = true, inspect }) {
  const { owner, repo } = context.repo;
  const currentVersion = process.env.IMAGE_VERSION;
  if (!versionPattern.test(currentVersion ?? '')) throw new Error('Missing current image version.');
  const releases = await github.paginate(github.rest.repos.listReleases, { owner, repo, per_page: 100 });
  const currentReleaseId = context.payload.release?.id
    ?? releases.find(r => !r.draft && r.tag_name.replace(/^v/, '') === currentVersion)?.id;
  // A manual version without a Release occupies one of the five image slots.
  // Keep its last image plus four Releases rather than breaking a retained Release.
  const releasePlan = selectReleases(releases, currentReleaseId, currentReleaseId ? 5 : 4);
  const account = await github.rest.users.getByUsername({ username: owner });
  const prefix = account.data.type === 'Organization' ? 'orgs' : 'users';
  const inventories = [];
  for (const service of services) {
    const packageName = `${repo.toLowerCase()}/${service}`;
    const path = `/${prefix}/${encodeURIComponent(owner)}/packages/container/${encodeURIComponent(packageName)}/versions`;
    const versions = await github.paginate(`GET ${path}`, { per_page: 100 });
    if (!versions.length) throw new Error('Empty package; refusing cleanup.');
    inventories.push({ service, packageName, path, versions });
  }
  // Publishing a GitHub Release starts the build; it does not prove that images
  // were published. A failed restore can leave a Release with no image at all.
  // Only skip missing tags when every package agrees and no release manifest
  // was attached. Partial publications and missing successful images still fail.
  const unbuiltReleases = releasePlan.retained.filter(release => {
    if (!Array.isArray(release.assets)) throw new Error('Missing release asset inventory; refusing cleanup.');
    const hasManifest = release.assets.some(asset => ['images.json', 'images.env', 'images.sha256'].includes(asset.name));
    const tag = release.tag_name.replace(/^v/, '');
    return !hasManifest && !inventories.some(inventory => inventory.versions.some(version => tagsOf(version).includes(tag)));
  });
  for (const release of unbuiltReleases) core.info(`Release has no published images or manifest: ${release.tag_name}; no image tag required.`);
  const releasesWithImages = releasePlan.retained.filter(release => !unbuiltReleases.includes(release));
  const plans = [];
  for (const { service, packageName, path, versions } of inventories) {
    let retainedTags = releasesWithImages.map(r => r.tag_name);
    if (service === 'automate' || service === 'itrack-a1') {
      // Releases published before this new package existed cannot require its image.
      // Still protect any such release that was rebuilt with this image later.
      const metadata = await github.request(`GET ${path.replace(/\/versions$/, '')}`);
      const created = Date.parse(metadata.data.created_at);
      if (!Number.isFinite(created)) throw new Error('Invalid package creation date.');
      retainedTags = releasesWithImages.filter(release => Date.parse(release.published_at) >= created
        || versions.some(version => tagsOf(version).includes(release.tag_name.replace(/^v/, ''))))
        .map(release => release.tag_name);
    }
    const image = `ghcr.io/${owner.toLowerCase()}/${packageName}`;
    const readManifest = inspect ? digest => inspect(image, digest) : digest => JSON.parse(execFileSync(
      'docker', ['buildx', 'imagetools', 'inspect', `${image}@${digest}`, '--raw'],
      { encoding: 'utf8', maxBuffer: 16 * 1024 * 1024, timeout: 60_000 }
    ));
    const plan = await planImages(versions, retainedTags, readManifest, currentVersion);
    plans.push({ service, path, ...plan });
  }
  // Read/validate the entire inventory before any mutation; print an audit plan.
  core.info(`Keep releases: ${releasePlan.retained.map(r => r.tag_name).join(', ')}`);
  for (const release of releasePlan.remove) core.info(`Delete release: ${release.tag_name} (${release.id}); Git tag stays.`);
  for (const plan of plans) {
    core.info(`${plan.service}: keep ${plan.retained.length} image versions plus their dependent manifests.`);
    for (const version of plan.remove) core.info(`Delete ${plan.service}: ${version.id} ${version.name} [${tagsOf(version).join(', ')}]`);
  }
  if (dryRun) { core.info('Preview only: nothing deleted.'); return { releasePlan, plans }; }
  // Delete old release records first so a package permission failure cannot leave
  // a visible old release pointing to an image we have just removed.
  for (const release of releasePlan.remove) {
    await github.rest.repos.deleteRelease({ owner, repo, release_id: release.id });
  }
  for (const plan of plans) {
    for (const version of plan.remove) await github.request(`DELETE ${plan.path}/${version.id}`);
  }
  core.info('Retention applied: five releases and five image versions per service.');
  return { releasePlan, plans };
}

module.exports = { selectReleases, planImages, run };
