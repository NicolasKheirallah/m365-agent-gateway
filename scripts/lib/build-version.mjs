// Reads the single <Version> element that Directory.Build.props declares for the solution (AGW-SEC-007).
// The release workflow's prepare job reads the same element, so the SBOM must name the same version.
const semver = /^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$/;

export function buildVersionFromProps(xml) {
  const versions = [...xml.matchAll(/<Version>([^<]*)<\/Version>/g)].map((match) => match[1].trim());
  if (versions.length !== 1) {
    throw new Error(`Directory.Build.props must declare exactly one <Version>; found ${versions.length}.`);
  }
  const [version] = versions;
  if (!semver.test(version)) {
    throw new Error(`Directory.Build.props <Version> '${version}' is not X.Y.Z or X.Y.Z-prerelease.`);
  }
  return version;
}
