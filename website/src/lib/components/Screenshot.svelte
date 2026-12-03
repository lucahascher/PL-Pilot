<script lang="ts">
	let {
		light,
		dark,
		alt,
		width,
		height,
		eager = false,
		class: className = ''
	}: {
		light: string;
		dark?: string;
		alt: string;
		width: number;
		height: number;
		eager?: boolean;
		class?: string;
	} = $props();
</script>

<!-- The screenshots are the plug-in's chat window, rendered by its test harness (docs/images). -->
<figure
	class="overflow-hidden rounded-xl border border-neutral-200 bg-white shadow-xl shadow-neutral-900/10 ring-1 ring-black/5 dark:border-neutral-800 dark:bg-neutral-900 dark:shadow-black/40 dark:ring-white/5 {className}"
>
	<picture>
		{#if dark}
			<source srcset={dark} media="(prefers-color-scheme: dark)" />
		{/if}
		<img
			src={light}
			{alt}
			{width}
			{height}
			loading={eager ? 'eager' : 'lazy'}
			decoding="async"
			class="block h-auto w-full"
		/>
	</picture>
</figure>
