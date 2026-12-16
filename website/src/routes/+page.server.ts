import { latestRelease } from '#lib/release.js';
import type { PageServerLoad } from './$types';

// Runs once when the site is built (prerendered): the download section shows the newest release and its checksum.
export const load: PageServerLoad = async () => ({ release: await latestRelease() });
