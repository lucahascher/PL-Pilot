<script lang="ts">
	import type { Snippet } from 'svelte';

	let {
		eyebrow,
		title,
		id,
		children
	}: { eyebrow: string; title: string; id?: string; children?: Snippet } = $props();
</script>

<div class="max-w-2xl">
	<!-- eyebrows are written as SQL comments: the audience reads PL/SQL all day -->
	<p class="font-mono text-sm text-brand-600 dark:text-brand-400">-- {eyebrow}</p>
	<h2
		{id}
		class="mt-2 text-3xl font-semibold tracking-tight text-balance text-neutral-950 sm:text-4xl dark:text-white"
	>
		{title}
	</h2>
	{#if children}
		<div class="mt-4 text-lg leading-relaxed text-pretty text-neutral-600 dark:text-neutral-400">
			{@render children()}
		</div>
	{/if}
</div>
