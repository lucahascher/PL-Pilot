<script lang="ts" module>
	// The 16px stroke icons of the plug-in's chat window (UI/Web/index.html), so the site looks like the tool.
	const PATHS = {
		compass:
			'<circle cx="8" cy="8" r="6"/><path d="M10.6 5.4L9.1 9.1 5.4 10.6 6.9 6.9z" fill="currentColor" stroke-width="1"/>',
		shield: '<path d="M8 1.6l5 1.9v4c0 3.1-2.1 5.5-5 6.9-2.9-1.4-5-3.8-5-6.9v-4l5-1.9z"/>',
		lock: '<rect x="3.5" y="7" width="9" height="6.8" rx="1"/><path d="M5.5 7V5a2.5 2.5 0 0 1 5 0v2"/>',
		check: '<path d="M3 8.5l3.2 3L13 4.5"/>',
		table: '<rect x="2.5" y="3" width="11" height="10" rx="1"/><path d="M2.5 6.5h11M6.5 6.5V13"/>',
		package:
			'<path d="M8 1.8l5.5 3v6.4L8 14.2l-5.5-3V4.8L8 1.8z"/><path d="M2.5 4.8L8 7.8l5.5-3M8 7.8v6.4"/>',
		braces:
			'<path d="M6 2.5c-1.4 0-2 .5-2 2V6c0 1-.5 1.5-1.5 2 1 .5 1.5 1 1.5 2v1.5c0 1.5.6 2 2 2M10 2.5c1.4 0 2 .5 2 2V6c0 1 .5 1.5 1.5 2-1 .5-1.5 1-1.5 2v1.5c0 1.5-.6 2-2 2"/>',
		terminal: '<path d="M3 4.5L6.5 8 3 11.5M8 12h5"/>',
		attach:
			'<path d="M10.5 5.5L6.2 9.8a1.2 1.2 0 0 0 1.7 1.7l4.6-4.6a2.5 2.5 0 0 0-3.5-3.5L4.4 8a3.7 3.7 0 0 0 5.3 5.3l3.6-3.6"/>',
		checklist:
			'<path d="M2.5 4.2l1.2 1.2 2-2.2M2.5 9.7l1.2 1.2 2-2.2M8 4.5h5.5M8 10h5.5"/>',
		sub: '<path d="M4.5 2.5v6a2 2 0 0 0 2 2h6M10 8l2.5 2.5L10 13"/>',
		agent:
			'<path d="M8 1.5c.6 3.1 1.9 4.4 5 5-3.1.6-4.4 1.9-5 5-.6-3.1-1.9-4.4-5-5 3.1-.6 4.4-1.9 5-5z"/>',
		gear: '<circle cx="8" cy="8" r="2"/><path d="M8 1.8v1.7M8 12.5v1.7M1.8 8h1.7M12.5 8h1.7M3.6 3.6l1.2 1.2M11.2 11.2l1.2 1.2M3.6 12.4l1.2-1.2M11.2 4.8l1.2-1.2"/><circle cx="8" cy="8" r="4.3"/>',
		rewind:
			'<path d="M2.8 8a5.2 5.2 0 1 0 1.6-3.8"/><path d="M2.6 2.2v3h3"/><path d="M8 5.2V8l2 1.3"/>',
		history: '<circle cx="8" cy="8" r="5.8"/><path d="M8 4.8V8l2.2 1.6"/>',
		eye: '<path d="M1.5 8s2.4-4.5 6.5-4.5S14.5 8 14.5 8s-2.4 4.5-6.5 4.5S1.5 8 1.5 8z"/><circle cx="8" cy="8" r="2"/>',
		eyeoff:
			'<path d="M1.5 8s2.4-4.5 6.5-4.5S14.5 8 14.5 8s-2.4 4.5-6.5 4.5S1.5 8 1.5 8z"/><circle cx="8" cy="8" r="2"/><path d="M2.5 13.5l11-11"/>',
		warning: '<path d="M8 2l6.3 11.3H1.7L8 2z"/><path d="M8 6.3v3.4M8 11.6v.1"/>',
		plan: '<path d="M5.5 4h8M5.5 8h8M5.5 12h8M2.5 4h.01M2.5 8h.01M2.5 12h.01"/>',
		newfile:
			'<path d="M9.5 1.5H4a1 1 0 0 0-1 1v11a1 1 0 0 0 1 1h8a1 1 0 0 0 1-1V5L9.5 1.5z"/><path d="M9.5 1.5V5H13"/>',
		insert: '<path d="M8 2v8M5 7l3 3 3-3M3 13.5h10"/>',
		play: '<path d="M5 3.5v9l7-4.5-7-4.5z"/>',
		chev: '<path d="M6 3.5L10.5 8 6 12.5"/>',
		account:
			'<circle cx="8" cy="5.5" r="2.8"/><path d="M2.8 14c.5-2.9 2.6-4.5 5.2-4.5s4.7 1.6 5.2 4.5"/>'
	} as const;

	export type IconName = keyof typeof PATHS;
</script>

<script lang="ts">
	let { name, class: className = 'size-5' }: { name: IconName; class?: string } = $props();
</script>

<svg
	class={className}
	viewBox="0 0 16 16"
	fill="none"
	stroke="currentColor"
	stroke-width="1.2"
	stroke-linecap="round"
	stroke-linejoin="round"
	aria-hidden="true">{@html PATHS[name]}</svg
>
