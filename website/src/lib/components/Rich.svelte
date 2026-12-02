<script lang="ts">
	// Renders a string in which `backticks` mark code, without {@html}.
	let { text }: { text: string } = $props();

	const parts = $derived(text.split('`'));
</script>

{#each parts as part, i (i)}{#if i % 2 === 1}<code
			class="rounded bg-neutral-100 px-[0.3em] py-px font-mono wrap-break-word text-[0.85em] text-neutral-800 dark:bg-neutral-800 dark:text-neutral-200"
			>{part}</code
		>{:else}{part}{/if}{/each}
