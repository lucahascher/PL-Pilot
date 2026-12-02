<script lang="ts">
	import Icon from './Icon.svelte';

	let { size = 'size-8' }: { size?: string } = $props();
</script>

<span
	class="inline-flex shrink-0 items-center justify-center rounded-full bg-brand-600 text-white {size}"
>
	<Icon name="compass" class="size-[60%]" />
</span>
