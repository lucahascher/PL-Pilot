<script lang="ts">
	import GitHubMark from './GitHubMark.svelte';
	import Logo from './Logo.svelte';
	import { DOWNLOAD_URL, REPO_URL } from '#lib/site.js';

	const links = [
		{ href: '#features', label: 'Features' },
		{ href: '#safety', label: 'Safety' },
		{ href: '#models', label: 'Models' },
		{ href: '#install', label: 'Install' }
	];
</script>

<header
	class="sticky top-0 z-40 border-b border-neutral-200/80 bg-white/80 backdrop-blur-md dark:border-neutral-800/80 dark:bg-neutral-950/80"
>
	<div class="mx-auto flex h-16 max-w-6xl items-center gap-6 px-4 sm:px-6">
		<a
			href="/"
			aria-label="PL/Pilot – home"
			class="flex items-center gap-2.5 font-semibold text-neutral-950 dark:text-white"
		>
			<Logo variant="full" class="h-6" />
			<span class="hidden text-[17px] tracking-tight sm:inline">PL/Pilot</span>
		</a>

		<nav aria-label="Sections" class="hidden md:block">
			<ul class="flex gap-1 text-sm">
				{#each links as link (link.href)}
					<li>
						<a
							href={link.href}
							class="rounded-md px-3 py-2 text-neutral-600 transition-colors hover:bg-neutral-100 hover:text-neutral-950 dark:text-neutral-400 dark:hover:bg-neutral-900 dark:hover:text-white"
							>{link.label}</a
						>
					</li>
				{/each}
			</ul>
		</nav>

		<div class="ml-auto flex items-center gap-2">
			<a
				href={REPO_URL}
				class="inline-flex size-9 items-center justify-center rounded-md text-neutral-600 transition-colors hover:bg-neutral-100 hover:text-neutral-950 dark:text-neutral-400 dark:hover:bg-neutral-900 dark:hover:text-white"
				aria-label="PL/Pilot on GitHub"
			>
				<GitHubMark />
			</a>
			<a
				href={DOWNLOAD_URL}
				class="inline-flex h-9 items-center rounded-md bg-brand-600 px-3.5 text-sm font-medium text-white shadow-sm transition-colors hover:bg-brand-700 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-600"
			>
				Download
			</a>
		</div>
	</div>
</header>
