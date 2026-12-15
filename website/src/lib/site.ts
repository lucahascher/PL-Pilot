export const REPO_URL = 'https://github.com/lucahascher/PL-Pilot';
export const RELEASES_URL = `${REPO_URL}/releases`;
/** Always the zip of the newest release. */
export const DOWNLOAD_URL = `${REPO_URL}/releases/latest/download/PLPilot.zip`;
/** SHA-256 checksum of that zip ("<hash>  PLPilot.zip", written by build.ps1 and attached to every release). */
export const CHECKSUM_URL = `${DOWNLOAD_URL}.sha256`;

/** A file in the repository, e.g. `doc('SECURITY.md')`. */
export const doc = (path: string) => `${REPO_URL}/blob/main/${path}`;

/**
 * Public address of the site (canonical URL, Open Graph). Set at build time with
 * VITE_SITE_URL, e.g. `https://plpilot.example.org`; left out of the page when empty.
 */
export const SITE_URL = (import.meta.env.VITE_SITE_URL ?? '').replace(/\/+$/, '');
