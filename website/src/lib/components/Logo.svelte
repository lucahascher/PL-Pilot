<script lang="ts">
	// The PL/Pilot logo, inline so it takes the colour of the theme (lighter blue in dark mode).
	// The files are made by tools/New-LogoAssets.ps1 from docs/images/logo.
	import full from '#lib/assets/logo-full.svg?raw';
	import small from '#lib/assets/logo-small.svg?raw';

	let {
		variant = 'small',
		class: className = 'h-8',
		decorative = true
	}: {
		/** 'full': the wide logo with spread wings; 'small': the square one. */
		variant?: 'full' | 'small';
		/** Size classes; the logo keeps its aspect ratio (set the height). */
		class?: string;
		/** Next to the name "PL/Pilot" the logo is decoration for screen readers. */
		decorative?: boolean;
	} = $props();
</script>

<span
	class="inline-block shrink-0 leading-none text-logo dark:text-logo-light [&>svg]:block [&>svg]:h-full [&>svg]:w-auto {className}"
	aria-hidden={decorative ? 'true' : undefined}
>
	<!-- eslint-disable-next-line svelte/no-at-html-tags -- our own SVG file from the repository -->
	{@html variant === 'full' ? full : small}
</span>
