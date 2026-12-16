import { REPO_URL } from './site.js';

/** The newest release as the download section shows it. */
export interface Release {
	version: string;
	/** SHA-256 of PLPilot.zip, lower case hex. */
	sha256: string;
	zipUrl: string;
	/** The checksum file of the release, if it has one (build.ps1 writes it, older releases may lack it). */
	checksumUrl: string | null;
}

const API = 'https://api.github.com/repos/lucahascher/PL-Pilot/releases/latest';
const HEX64 = /^[0-9a-f]{64}$/;

interface Asset {
	name: string;
	digest?: string | null;
	browser_download_url: string;
}

/**
 * Reads the newest release once, when the site is built (the site ships no JavaScript): its version and the SHA-256
 * of PLPilot.zip – from GitHub's own digest of the uploaded file, or else from the PLPilot.zip.sha256 file of the
 * release. The website workflow builds the site again whenever a release is published. Null when GitHub cannot be
 * reached at build time; the page then links the checksum file of the latest release instead.
 */
export async function latestRelease(fetchFn: typeof fetch = fetch): Promise<Release | null> {
	try {
		const res = await fetchFn(API, {
			headers: { Accept: 'application/vnd.github+json', 'User-Agent': 'plpilot-site-build' }
		});
		if (res.ok) {
			const rel = (await res.json()) as { tag_name?: string; assets?: Asset[] };
			const zip = rel.assets?.find((a) => a.name === 'PLPilot.zip');
			const file = rel.assets?.find((a) => a.name === 'PLPilot.zip.sha256');
			let sha256 = zip?.digest?.startsWith('sha256:') ? zip.digest.slice(7).toLowerCase() : '';
			if (!HEX64.test(sha256) && file) sha256 = await readChecksumFile(fetchFn, file.browser_download_url);
			if (rel.tag_name && zip && HEX64.test(sha256))
				return { version: rel.tag_name, sha256, zipUrl: zip.browser_download_url, checksumUrl: file?.browser_download_url ?? null };
		}
		// without the API (rate limit): the redirect of "latest" names the version, the checksum file has the hash
		const first = await fetchFn(`${REPO_URL}/releases/latest/download/PLPilot.zip.sha256`, { redirect: 'manual' });
		const tag = /\/releases\/download\/([^/]+)\//.exec(first.headers.get('location') ?? '')?.[1];
		if (!tag) return null;
		const checksumUrl = `${REPO_URL}/releases/download/${tag}/PLPilot.zip.sha256`;
		const sha256 = await readChecksumFile(fetchFn, checksumUrl);
		if (!HEX64.test(sha256)) return null;
		return { version: decodeURIComponent(tag), sha256, zipUrl: `${REPO_URL}/releases/download/${tag}/PLPilot.zip`, checksumUrl };
	} catch (e) {
		console.warn('Latest release not available for the download section:', e);
		return null;
	}
}

/** The hash from a "<hash>  PLPilot.zip" file (as sha256sum and build.ps1 write it). */
async function readChecksumFile(fetchFn: typeof fetch, url: string): Promise<string> {
	const res = await fetchFn(url);
	if (!res.ok) return '';
	return ((await res.text()).trim().split(/\s+/)[0] ?? '').toLowerCase();
}
