// Every page is rendered to plain HTML at build time and ships without JavaScript,
// so the site can be served with a strict Content-Security-Policy (script-src 'none').
export const prerender = true;
export const csr = false;
