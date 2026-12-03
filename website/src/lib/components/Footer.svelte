<script lang="ts">
	import Logo from './Logo.svelte';
	import { RELEASES_URL, REPO_URL, doc } from '#lib/site.js';

	const columns = [
		{
			title: 'Project',
			links: [
				{ href: REPO_URL, label: 'Source on GitHub' },
				{ href: RELEASES_URL, label: 'Releases' },
				{ href: doc('RELEASE_NOTES.md'), label: 'Release notes' },
				{ href: `${REPO_URL}/issues`, label: 'Issues' }
			]
		},
		{
			title: 'Docs',
			links: [
				{ href: doc('README.md'), label: 'README' },
				{ href: doc('ANLEITUNG.md'), label: 'Kurzanleitung (Deutsch)' },
				{ href: doc('SECURITY.md'), label: 'Security model' },
				{ href: doc('THIRD-PARTY-NOTICES.md'), label: 'Third-party notices' }
			]
		}
	];
</script>

<footer class="border-t border-neutral-200 dark:border-neutral-800">
	<div class="mx-auto max-w-6xl px-4 py-12 sm:px-6">
		<div class="grid gap-10 sm:grid-cols-[1fr_auto_auto] sm:gap-16">
			<div class="max-w-sm">
				<div class="flex items-center gap-2.5 font-semibold text-neutral-950 dark:text-white">
					<Logo size="size-7" />
					<span class="tracking-tight">PL/Pilot</span>
				</div>
				<p class="mt-3 text-sm leading-relaxed text-neutral-600 dark:text-neutral-400">
					An AI coding agent plug-in for PL/SQL Developer. Free and open source under the MIT
					license.
				</p>
			</div>
			{#each columns as column (column.title)}
				<div>
					<h3 class="text-sm font-semibold text-neutral-950 dark:text-white">{column.title}</h3>
					<ul class="mt-3 space-y-2 text-sm">
						{#each column.links as link (link.href)}
							<li>
								<a
									href={link.href}
									class="text-neutral-600 hover:text-brand-600 dark:text-neutral-400 dark:hover:text-brand-400"
									>{link.label}</a
								>
							</li>
						{/each}
					</ul>
				</div>
			{/each}
		</div>

		<div
			class="mt-12 space-y-3 border-t border-neutral-200 pt-6 text-xs leading-relaxed text-neutral-500 dark:border-neutral-800"
		>
			<p>
				© 2026 Luca Hascher · This site sets no cookies, loads nothing from third parties and
				tracks nobody.
			</p>
			<p>
				PL/Pilot is an independent project and is not affiliated with or endorsed by Allround
				Automations or Oracle. PL/SQL Developer is a trademark of Allround Automations; Oracle is a
				registered trademark of Oracle Corporation and/or its affiliates.
			</p>
		</div>
	</div>
</footer>
