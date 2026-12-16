<script lang="ts">
	import './layout.css';
	import type { LayoutProps } from './$types';

	let { children }: LayoutProps = $props();
</script>

<svelte:head>
	<!-- served from static/ (not imported): Vite would inline it as a data: URI, which the CSP blocks.
	     ?v=…: browsers keep favicons in a cache of their own – a new address makes them load the logo
	     instead of showing the old compass; change it when the icon changes again -->
	<link rel="icon" href="/favicon.svg?v=logo2" type="image/svg+xml" />
</svelte:head>

{@render children()}
