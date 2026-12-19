<script lang="ts">
	import Footer from '#lib/components/Footer.svelte';
	import GitHubMark from '#lib/components/GitHubMark.svelte';
	import Header from '#lib/components/Header.svelte';
	import Icon, { type IconName } from '#lib/components/Icon.svelte';
	import Logo from '#lib/components/Logo.svelte';
	import Rich from '#lib/components/Rich.svelte';
	import Screenshot from '#lib/components/Screenshot.svelte';
	import SectionHeading from '#lib/components/SectionHeading.svelte';
	import { CHECKSUM_URL, DOWNLOAD_URL, REPO_URL, SITE_URL, doc } from '#lib/site.js';

	import chatLight from '#lib/assets/screenshots/chat.png';
	import chatDark from '#lib/assets/screenshots/chat-dark.png';
	import approval from '#lib/assets/screenshots/approval.png';
	import uncommitted from '#lib/assets/screenshots/uncommitted.png';

	// the newest release and the SHA-256 of its zip, read when the site was built (see +page.server.ts)
	let { data } = $props();
	const release = $derived(data.release);

	const title ='PL/Pilot — AI coding agent for PL/SQL Developer';
	const description =
		'An AI coding agent plug-in that works inside PL/SQL Developer: it reads and edits your editor windows, explores the data dictionary, runs queries, compiles PL/SQL and fixes compile errors — and asks before every change. Works with any OpenAI-compatible model.';

	type Item = { icon: IconName; title: string; text: string; tools?: string[] };

	// The conversation shown in the hero screenshot, step by step
	const walkthrough = [
		{ who: 'You ask:', text: '“list_emps is slow, please fix it and compile the package.”' },
		{ who: 'Reads', text: 'the open Program window and the `EMP` table.' },
		{ who: 'Edits', text: 'the query in your editor — you see the diff and allow it.' },
		{ who: 'Compiles', text: 'the package body into the database. No errors.' }
	];

	const companyPc: Item[] = [
		{
			icon: 'account',
			title: 'No admin rights',
			text: 'Installs into your user profile. You only point PL/SQL Developer’s Plug-Ins directory at it.'
		},
		{
			icon: 'package',
			title: 'Runs inside the IDE',
			text: 'A DLL loaded by plsqldev.exe — no extra executable for AppLocker to block.'
		},
		{
			icon: 'check',
			title: 'Nothing to install',
			text: 'Needs only .NET Framework 4.8 and WebView2, both part of Windows 10 and 11.'
		},
		{
			icon: 'compass',
			title: 'Your model, your server',
			text: 'Any OpenAI-compatible endpoint: Ollama, vLLM, LM Studio, LiteLLM or a hosted API.'
		}
	];

	const features: Item[] = [
		{
			icon: 'braces',
			title: 'Works in your editor',
			text: 'Edits the active SQL, Program, Test or Command window with a diff, opens objects and reads the result grid of your last query. Select lines and ask “make this faster” — the selection goes with your message. Compiles and loops until the code compiles, with Oracle’s compiler warnings in view.',
			tools: ['edit_editor', 'compile_plsql', 'get_result_grid']
		},
		{
			icon: 'table',
			title: 'Knows your database',
			text: 'Knows the Oracle version and NLS settings of the connection, describes tables with optimizer statistics, searches source code, reads DDL and runs `EXPLAIN PLAN`. Type `@EMP_API` to attach an object.',
			tools: ['describe_object', 'search_source', 'explain_plan']
		},
		{
			icon: 'package',
			title: 'The whole picture in one step',
			text: 'One call returns a dossier of several objects: their full source or structure, what they use, the code that calls or writes them, and their foreign-key neighbours. It replaces a dozen slow look-up round trips.',
			tools: ['explore_objects']
		},
		{
			icon: 'sub',
			title: 'Impact analysis and error stacks',
			text: 'Shows what uses an object, down to the source lines that use a single column, and recompiles what a change invalidated. Paste an `ORA-06512` stack and see the source line of every frame.',
			tools: ['find_dependencies', 'resolve_error_stack']
		},
		{
			icon: 'play',
			title: 'Measures instead of guessing',
			text: 'Runs a statement with its actual plan — estimated vs. actual rows per step — and proves a rewrite: same rows, numbers before and after. Writes and runs utPLSQL tests and reports coverage.',
			tools: ['measure_sql', 'run_unit_tests']
		},
		{
			icon: 'newfile',
			title: 'Your source files, too',
			text: 'Point it at your version-controlled project folder: it knows which file holds which package, whether the file matches the database, and asks whether a change goes to the database, the files or both. Changed files are listed at the end.',
			tools: ['find_object_files', 'edit_file', 'search_files']
		},
		{
			icon: 'checklist',
			title: 'Handles real tasks',
			text: 'A task list for multi-step work, Plan mode to investigate before anything changes, parallel helper agents for broad research and automatic context compaction for long sessions.',
			tools: ['update_tasks', 'run_subtask']
		},
		{
			icon: 'plan',
			title: 'Steer it while it works',
			text: 'Keep typing while the agent works: your message is read after its current step, without stopping the request. And when a decision is yours — which of two procedures, which duplicate rows to keep — it asks with answer buttons instead of guessing.',
			tools: ['ask_user']
		},
		{
			icon: 'history',
			title: 'Remembers across chats',
			text: 'How you work, which schema holds what, how you deploy and test: the agent keeps what it learned in one tidy memory for all chats and merges entries on the same topic. Say “remember …” or “forget …” to control it.',
			tools: ['save_memory', 'read_memory']
		},
		{
			icon: 'attach',
			title: 'Reaches your other systems',
			text: 'Connect MCP servers over HTTP — the ticket system, version control — and the agent reads the ticket and the commit history before it goes into the packages. You choose which of a server’s tools it may use.',
			tools: ['MCP over HTTP']
		},
		{
			icon: 'agent',
			title: 'Skills for recurring work',
			text: 'Release scripts, review checklists, test conventions: your team’s know-how as `SKILL.md` skills, the format other AI coding tools use. Loaded when a request matches, or started with `/name`.',
			tools: ['load_skill']
		},
		{
			icon: 'gear',
			title: 'One configuration for the team',
			text: 'Ship a `settings.json` with the plug-in: every colleague starts with the same server, model, rules, skills and safety settings, and keeps their own changes. English and German interface.',
			tools: ['settings.json', 'AGENTS.md']
		}
	];

	const safety: Item[] = [
		{
			icon: 'shield',
			title: 'Every change needs your approval',
			text: 'Editor edits, file writes, compiles and statements arrive as a card with the SQL or a diff: Allow, Always Allow, Reject with feedback — or open it in PL/SQL Developer’s diff viewer. Changes you allowed in advance still show their diff. An approval only counts for the connection it was shown for.'
		},
		{
			icon: 'warning',
			title: 'Dangerous statements always ask',
			text: '`DROP`, `TRUNCATE`, `DELETE`, `COMMIT`, `GRANT`, dynamic SQL, `UPDATE` without `WHERE` and logon triggers ask every time — even with auto-approve.'
		},
		{
			icon: 'lock',
			title: 'Production stays read-only',
			text: 'Connections that look like production — `*PROD*` or `*PRD*` by default — are read-only for the agent. The patterns are matched against the database’s own names, so an alias does not get around them.'
		},
		{
			icon: 'account',
			title: 'Your session stays yours',
			text: 'The agent works in its own database session on a background thread: it never touches your transaction, and its uncommitted DML waits for your Commit or Rollback. Without a session of its own it only reads, unless you allow more.'
		},
		{
			icon: 'rewind',
			title: 'Undo and rewind',
			text: 'PL/SQL units are backed up before they are replaced. Revert a single edit, or rewind the whole task to any message — only where nothing changed since, so your own work is never overwritten.'
		},
		{
			icon: 'history',
			title: 'No runaway queries',
			text: 'Before each query the agent reads Oracle’s runtime estimate. At 60 seconds or more, it asks you first.'
		}
	];

	const privacy = [
		'Prompts, code and query results go only to the LLM endpoint you configure.',
		'No telemetry. The chat page cannot load anything from the internet.',
		'The connection password is never read; the API key and MCP tokens are encrypted for your Windows user.',
		'Chat history and the agent’s memory stay on your PC: on or off, kept as long as you decide.'
	];

	const servers: { name: string; url: string; note: string; plain?: boolean }[] = [
		{ name: 'Ollama', url: 'http://localhost:11434/v1', note: 'use a model with tool support' },
		{
			name: 'vLLM',
			url: 'http://your-server:8000/v1',
			note: 'start it with auto tool choice and a tool-call parser'
		},
		{ name: 'LM Studio', url: 'http://localhost:1234/v1', note: 'enable the local server' },
		{
			name: 'LiteLLM, gateways, hosted APIs',
			url: 'the endpoint’s /v1 address',
			note: 'set the API key in the settings',
			plain: true
		}
	];

	const modelNotes = [
		'Detects the model’s context window, which drives the token meter and when the conversation is compacted.',
		'Shows reasoning output as a collapsible “Thinking” section.',
		'Lets helper agents use a smaller, faster model.',
		'HTTPS with the Windows certificate store, optional certificate pinning and the system proxy.'
	];

	// the check of the download: with the checksum known at build time it is part of the command (one line to copy)
	const steps = $derived([
		release
			? {
					title: 'Download and check',
					text: `Get \`PLPilot.zip\` (version ${release.version}) and run the check in its folder: it prints \`True\` when the zip has exactly the published checksum. Then extract it.`,
					code: `(Get-FileHash .\\PLPilot.zip).Hash -eq '${release.sha256}'`
				}
			: {
					title: 'Download and check',
					text: 'Get `PLPilot.zip` and its checksum `PLPilot.zip.sha256` from the latest release. The check prints `True` when the zip is exactly the published one. Then extract it.',
					code: '(Get-FileHash .\\PLPilot.zip).Hash -eq (Get-Content .\\PLPilot.zip.sha256).Split()[0]'
				},
		{
			title: 'Install for your user',
			text: 'Copies the plug-in to `%LOCALAPPDATA%\\PlsqlDevAgent\\PlugIns` — no administrator rights.',
			code: 'powershell -ExecutionPolicy Bypass -File .\\install.ps1'
		},
		{
			title: 'Point PL/SQL Developer to it',
			text: 'Configure → Preferences → Options → Plug-Ins directory, then restart. The Plug-Ins ribbon tab now has a PL-Pilot group.'
		},
		{
			title: 'Connect a model',
			text: 'PL-Pilot → Settings: enter the base URL, click Test, pick a model and save. Then open the chat.'
		}
	]);

	const requirements = [
		'Windows 10/11 x64 with .NET Framework 4.8 and the WebView2 runtime — both part of current Windows',
		'PL/SQL Developer 64 bit — developed and tested with version 17',
		'An OpenAI-compatible endpoint whose model supports tool calling'
	];
</script>

<svelte:head>
	<title>{title}</title>
	<meta name="description" content={description} />
	<meta property="og:type" content="website" />
	<meta property="og:title" content={title} />
	<meta property="og:description" content={description} />
	{#if SITE_URL}
		<link rel="canonical" href="{SITE_URL}/" />
		<meta property="og:url" content="{SITE_URL}/" />
	{/if}
</svelte:head>

<a
	href="#main"
	class="sr-only focus:not-sr-only focus:fixed focus:top-3 focus:left-3 focus:z-50 focus:rounded-md focus:bg-brand-600 focus:px-3 focus:py-2 focus:text-sm focus:text-white"
	>Skip to content</a
>

<Header />

<main id="main">
	<!-- Hero -->
	<section class="relative isolate overflow-hidden">
		<div
			class="absolute inset-0 -z-10 bg-[linear-gradient(to_right,var(--color-neutral-200)_1px,transparent_1px),linear-gradient(to_bottom,var(--color-neutral-200)_1px,transparent_1px)] mask-[radial-gradient(ellipse_80%_60%_at_50%_0%,black_40%,transparent_100%)] bg-size-[44px_44px] opacity-70 dark:bg-[linear-gradient(to_right,var(--color-neutral-800)_1px,transparent_1px),linear-gradient(to_bottom,var(--color-neutral-800)_1px,transparent_1px)] dark:opacity-50"
		></div>
		<div
			class="absolute -top-48 left-1/2 -z-10 h-[520px] w-[960px] -translate-x-1/2 rounded-full bg-brand-400/20 blur-3xl dark:bg-brand-600/20"
		></div>

		<div
			class="mx-auto grid grid-cols-1 max-w-6xl items-start gap-14 px-4 pt-16 pb-20 sm:px-6 sm:pt-24 lg:grid-cols-[minmax(0,1fr)_400px] lg:gap-16"
		>
			<div class="lg:pt-6">
				<!-- a little higher and further towards the middle than the text below it (the user's choice) -->
				<Logo variant="full" class="mb-8 -mt-4 h-20 max-[410px]:hidden sm:-mt-8 sm:ml-6 sm:h-24 lg:-mt-14 lg:ml-14" decorative={false} />

				<h1
					class="mt-6 text-4xl font-semibold tracking-tight text-balance text-neutral-950 sm:text-5xl lg:text-[3.5rem] lg:leading-[1.08] dark:text-white"
				>
					An AI coding agent that lives inside
					<span class="text-brand-600 dark:text-brand-400">PL/SQL Developer</span>
				</h1>
				<p
					class="mt-6 max-w-xl text-lg leading-relaxed text-pretty text-neutral-600 dark:text-neutral-400"
				>
					PL/Pilot reads and edits your editor windows, explores the data dictionary, runs queries,
					compiles PL/SQL and fixes compile errors — and asks you before every change.
				</p>

				<div class="mt-8 flex flex-wrap gap-3">
					<a
						href={DOWNLOAD_URL}
						class="inline-flex h-11 items-center gap-2 rounded-lg bg-brand-600 px-5 font-medium text-white shadow-sm shadow-brand-900/20 transition-colors hover:bg-brand-700 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-600"
					>
						<Icon name="insert" class="size-4" />
						Download PLPilot.zip
					</a>
					<a
						href={REPO_URL}
						class="inline-flex h-11 items-center gap-2 rounded-lg border border-neutral-300 bg-white px-5 font-medium text-neutral-900 transition-colors hover:border-neutral-400 hover:bg-neutral-50 dark:border-neutral-700 dark:bg-neutral-900 dark:text-white dark:hover:border-neutral-600 dark:hover:bg-neutral-800"
					>
						<GitHubMark class="size-4" />
						View on GitHub
					</a>
				</div>
				<p class="mt-4 text-sm text-neutral-500">
					Free and open source (MIT) · Windows 10/11 x64 · PL/SQL Developer 64 bit
				</p>
				{#if release}
					<!-- the checksum of the download, so everyone can see what the right zip is -->
					<p class="mt-2 max-w-xl text-xs leading-relaxed text-neutral-500">
						<span class="font-medium text-neutral-700 dark:text-neutral-300"
							>Version {release.version}</span
						>
						· SHA-256 of PLPilot.zip:
						<code
							class="font-mono break-all text-neutral-700 select-all dark:text-neutral-300"
							>{release.sha256}</code
						>
					</p>
				{/if}

				<ol
					class="mt-12 hidden max-w-xl rounded-xl border border-neutral-200 bg-white/70 p-2 backdrop-blur-sm sm:block dark:border-neutral-800 dark:bg-neutral-900/60"
					aria-label="What the screenshot shows"
				>
					{#each walkthrough as step, i (step.who)}
						<li class="flex items-baseline gap-3 rounded-lg px-3 py-2.5">
							<span
								class="flex size-6 shrink-0 translate-y-0.5 items-center justify-center self-start rounded-full bg-brand-50 font-mono text-xs text-brand-700 dark:bg-brand-950 dark:text-brand-300"
								>{i + 1}</span
							>
							<p class="text-[15px] text-neutral-600 dark:text-neutral-400">
								<span class="font-medium text-neutral-950 dark:text-white">{step.who}</span>
								<Rich text={step.text} />
							</p>
						</li>
					{/each}
				</ol>
			</div>

			<div class="relative mx-auto w-full max-w-[420px] lg:max-w-none">
				<Screenshot
					light={chatLight}
					dark={chatDark}
					width={504}
					height={941}
					eager
					alt="PL/Pilot fixing a slow procedure: it reads the editor, looks up the table, edits the code with a diff and compiles the package body"
				/>
			</div>
		</div>
	</section>

	<!-- Company PCs -->
	<section
		aria-labelledby="company-pcs"
		class="border-y border-neutral-200 bg-neutral-50 dark:border-neutral-800 dark:bg-neutral-900/40"
	>
		<div class="mx-auto max-w-6xl px-4 py-14 sm:px-6">
			<h2
				id="company-pcs"
				class="text-sm font-semibold tracking-wide text-neutral-500 uppercase dark:text-neutral-400"
			>
				Made for locked-down company PCs
			</h2>
			<ul class="mt-8 grid gap-8 sm:grid-cols-2 lg:grid-cols-4">
				{#each companyPc as item (item.title)}
					<li class="flex gap-4">
						<span
							class="flex size-10 shrink-0 items-center justify-center rounded-lg border border-neutral-200 bg-white text-brand-600 shadow-sm dark:border-neutral-800 dark:bg-neutral-900 dark:text-brand-400"
						>
							<Icon name={item.icon} />
						</span>
						<div>
							<h3 class="font-medium text-neutral-950 dark:text-white">{item.title}</h3>
							<p class="mt-1 text-sm leading-relaxed text-neutral-600 dark:text-neutral-400">
								{item.text}
							</p>
						</div>
					</li>
				{/each}
			</ul>
		</div>
	</section>

	<!-- Features -->
	<section aria-labelledby="features" class="mx-auto max-w-6xl px-4 py-24 sm:px-6">
		<SectionHeading id="features" eyebrow="features" title="Built for Oracle work, not bolted on">
			In the spirit of Claude Code or OpenCode, but for Oracle developers and the IDE they already
			use — with nearly forty tools for the editor, the database and your project files.
		</SectionHeading>

		<ul class="mt-14 grid grid-cols-1 gap-px overflow-hidden rounded-2xl border border-neutral-200 bg-neutral-200 sm:grid-cols-2 lg:grid-cols-3 dark:border-neutral-800 dark:bg-neutral-800">
			{#each features as feature (feature.title)}
				<li class="flex flex-col bg-white p-6 sm:p-7 dark:bg-neutral-950">
					<span
						class="flex size-9 items-center justify-center rounded-lg bg-brand-50 text-brand-600 dark:bg-brand-950 dark:text-brand-400"
					>
						<Icon name={feature.icon} />
					</span>
					<h3 class="mt-5 font-semibold text-neutral-950 dark:text-white">{feature.title}</h3>
					<p class="mt-2 flex-1 text-[15px] leading-relaxed text-neutral-600 dark:text-neutral-400">
						<Rich text={feature.text} />
					</p>
					{#if feature.tools}
						<ul class="mt-5 flex flex-wrap gap-1.5" aria-label="Tools">
							{#each feature.tools as tool (tool)}
								<li
									class="rounded-md border border-neutral-200 px-2 py-0.5 font-mono text-xs text-neutral-500 dark:border-neutral-800 dark:text-neutral-400"
								>
									{tool}
								</li>
							{/each}
						</ul>
					{/if}
				</li>
			{/each}
		</ul>
	</section>

	<!-- Safety -->
	<section
		aria-labelledby="safety"
		class="border-y border-neutral-200 bg-neutral-50 dark:border-neutral-800 dark:bg-neutral-900/40"
	>
		<div class="mx-auto max-w-6xl px-4 py-24 sm:px-6">
			<SectionHeading id="safety" eyebrow="safety" title="You stay in control">
				An agent that can compile into your database has to be careful. PL/Pilot shows you every
				change first and keeps a way back.
			</SectionHeading>

			<div class="mt-14 grid grid-cols-1 items-start gap-14 lg:grid-cols-[minmax(0,1fr)_420px]">
				<ul class="grid gap-x-10 gap-y-9 sm:grid-cols-2">
					{#each safety as item (item.title)}
						<li>
							<div class="flex items-center gap-3">
								<span class="text-brand-600 dark:text-brand-400"><Icon name={item.icon} /></span>
								<h3 class="font-semibold text-neutral-950 dark:text-white">{item.title}</h3>
							</div>
							<p class="mt-2 text-[15px] leading-relaxed text-neutral-600 dark:text-neutral-400">
								<Rich text={item.text} />
							</p>
						</li>
					{/each}
				</ul>

				<div class="mx-auto grid grid-cols-1 w-full max-w-[420px] gap-6">
					<Screenshot
						light={approval}
						width={504}
						height={521}
						alt="An approval card for an UPDATE statement with the buttons Allow, Always Allow and Reject and a feedback field"
					/>
					<Screenshot
						light={uncommitted}
						width={504}
						height={521}
						alt="After the update the statement is listed as an uncommitted change with Commit and Rollback buttons"
					/>
				</div>
			</div>
		</div>
	</section>

	<!-- Privacy -->
	<section aria-labelledby="privacy" class="bg-brand-950 text-white">
		<div class="mx-auto grid grid-cols-1 max-w-6xl gap-10 px-4 py-20 sm:px-6 lg:grid-cols-[minmax(0,5fr)_minmax(0,7fr)]">
			<div>
				<p class="font-mono text-sm text-brand-300">-- privacy</p>
				<h2 id="privacy" class="mt-2 text-3xl font-semibold tracking-tight text-balance">
					Your code goes where you send it. Nowhere else.
				</h2>
				<p class="mt-4 leading-relaxed text-brand-100/80">
					Run the model on your own server and nothing leaves your network.
					<a
						href={doc('SECURITY.md')}
						class="font-medium text-white underline decoration-brand-400 underline-offset-4 hover:decoration-white"
						>Read the security model</a
					>
				</p>
			</div>
			<ul class="grid gap-x-8 gap-y-5 sm:grid-cols-2">
				{#each privacy as point (point)}
					<li class="flex gap-3 rounded-xl border border-white/10 bg-white/5 p-5">
						<Icon name="check" class="mt-0.5 size-5 shrink-0 text-brand-300" />
						<p class="leading-relaxed text-brand-50">{point}</p>
					</li>
				{/each}
			</ul>
		</div>
	</section>

	<!-- Models -->
	<section aria-labelledby="models" class="mx-auto max-w-6xl px-4 py-24 sm:px-6">
		<SectionHeading id="models" eyebrow="models" title="Bring your own model">
			PL/Pilot talks to any OpenAI-compatible chat completions endpoint whose model supports tool
			calling — on your own server or hosted. Tested with DeepSeek and Qwen 3.
		</SectionHeading>

		<div class="mt-12 grid grid-cols-1 items-start gap-10 lg:grid-cols-[minmax(0,7fr)_minmax(0,5fr)]">
			<div
				class="overflow-x-auto rounded-xl border border-neutral-200 dark:border-neutral-800"
				role="region"
				aria-label="Example endpoints"
				tabindex="-1"
			>
				<table class="w-full text-left text-sm">
					<thead class="bg-neutral-50 text-neutral-500 dark:bg-neutral-900 dark:text-neutral-400">
						<tr>
							<th scope="col" class="px-4 py-3 font-medium">Server</th>
							<th scope="col" class="hidden px-4 py-3 font-medium sm:table-cell">Base URL</th>
							<th scope="col" class="hidden px-4 py-3 font-medium sm:table-cell">Notes</th>
						</tr>
					</thead>
					<tbody class="divide-y divide-neutral-200 dark:divide-neutral-800">
						{#each servers as server (server.name)}
							{@const urlClass = server.plain
								? 'text-neutral-600 dark:text-neutral-400'
								: 'font-mono text-[13px] whitespace-nowrap text-brand-700 dark:text-brand-300'}
							<tr class="align-top">
								<th scope="row" class="px-4 py-3 font-medium text-neutral-950 dark:text-white">
									{server.name}
									<!-- phones: one column, URL and note stacked under the name -->
									<span class="mt-1 block font-normal sm:hidden {urlClass}">{server.url}</span>
									<span class="mt-0.5 block font-normal text-neutral-500 sm:hidden">{server.note}</span>
								</th>
								<td class="hidden px-4 py-3 sm:table-cell {urlClass}">
									{server.url}
								</td>
								<td class="hidden px-4 py-3 text-neutral-600 sm:table-cell dark:text-neutral-400">
									{server.note}
								</td>
							</tr>
						{/each}
					</tbody>
				</table>
			</div>

			<ul class="space-y-4">
				{#each modelNotes as note (note)}
					<li class="flex gap-3 text-[15px] leading-relaxed text-neutral-600 dark:text-neutral-400">
						<Icon name="check" class="mt-1 size-4 shrink-0 text-brand-600 dark:text-brand-400" />
						{note}
					</li>
				{/each}
			</ul>
		</div>
	</section>

	<!-- Install -->
	<section
		aria-labelledby="install"
		class="border-t border-neutral-200 bg-neutral-50 dark:border-neutral-800 dark:bg-neutral-900/40"
	>
		<div class="mx-auto max-w-6xl px-4 py-24 sm:px-6">
			<SectionHeading id="install" eyebrow="install" title="Running in five minutes">
				No installer that needs an administrator, no service, no extra runtime.
			</SectionHeading>

			<div class="mt-14 grid grid-cols-1 items-start gap-10 lg:grid-cols-[minmax(0,7fr)_minmax(0,5fr)]">
				<ol class="space-y-4">
					{#each steps as step, i (step.title)}
						<li
							class="flex gap-5 rounded-xl border border-neutral-200 bg-white p-5 sm:p-6 dark:border-neutral-800 dark:bg-neutral-950"
						>
							<span
								class="flex size-8 shrink-0 items-center justify-center rounded-full bg-brand-600 font-mono text-sm font-medium text-white"
								>{i + 1}</span
							>
							<div class="min-w-0 flex-1">
								<h3 class="font-semibold text-neutral-950 dark:text-white">{step.title}</h3>
								{#if step.code}
									<pre
										class="mt-3 overflow-x-auto rounded-lg bg-neutral-950 px-4 py-3 font-mono text-[13px] text-neutral-100 dark:bg-black dark:ring-1 dark:ring-neutral-800"><code
											><span class="text-neutral-500 select-none">PS&gt; </span>{step.code}</code
										></pre>
								{/if}
								<p class="mt-2 text-[15px] leading-relaxed text-neutral-600 dark:text-neutral-400">
									<Rich text={step.text} />
								</p>
								{#if i === 0 && release}
									<div
										class="mt-3 rounded-lg border border-brand-200 bg-brand-50 px-4 py-3 dark:border-brand-800 dark:bg-brand-950"
									>
										<div class="text-sm font-medium text-neutral-950 dark:text-white">
											SHA-256 of PLPilot.zip {release.version}
										</div>
										<code
											class="mt-1 block font-mono text-[13px] break-all text-brand-800 select-all dark:text-brand-200"
											>{release.sha256}</code
										>
										<p class="mt-1 text-xs text-neutral-600 dark:text-neutral-400">
											The check above prints <code>True</code> when your download has exactly this checksum.
										</p>
									</div>
								{/if}
								{#if i === 0}
									<div class="mt-3 flex flex-wrap gap-x-6 gap-y-2">
										<a
											href={release?.zipUrl ?? DOWNLOAD_URL}
											class="inline-flex items-center gap-1.5 text-sm font-medium text-brand-600 hover:text-brand-700 dark:text-brand-400 dark:hover:text-brand-300"
										>
											{release ? `Download PLPilot.zip ${release.version}` : 'Download the latest release'}
											<Icon name="chev" class="size-3.5" />
										</a>
										<!-- the checksum file: older releases have none (then the checksum above is GitHub's) -->
										{#if !release || release.checksumUrl}
											<a
												href={release?.checksumUrl ?? CHECKSUM_URL}
												class="inline-flex items-center gap-1.5 text-sm font-medium text-brand-600 hover:text-brand-700 dark:text-brand-400 dark:hover:text-brand-300"
											>
												SHA-256 checksum file
												<Icon name="chev" class="size-3.5" />
											</a>
										{/if}
									</div>
								{/if}
							</div>
						</li>
					{/each}
				</ol>

				<aside class="space-y-6">
					<div
						class="rounded-xl border border-neutral-200 bg-white p-6 dark:border-neutral-800 dark:bg-neutral-950"
					>
						<h3 class="font-semibold text-neutral-950 dark:text-white">Requirements</h3>
						<ul class="mt-4 space-y-3">
							{#each requirements as req (req)}
								<li class="flex gap-3 text-[15px] leading-relaxed text-neutral-600 dark:text-neutral-400">
									<Icon name="check" class="mt-1 size-4 shrink-0 text-brand-600 dark:text-brand-400" />
									{req}
								</li>
							{/each}
						</ul>
					</div>
					<div
						class="rounded-xl border border-dashed border-neutral-300 p-6 dark:border-neutral-700"
					>
						<h3 class="font-semibold text-neutral-950 dark:text-white">Rolling it out to a team?</h3>
						<p class="mt-2 text-[15px] leading-relaxed text-neutral-600 dark:text-neutral-400">
							<Rich
								text={'Export your settings and put them next to `install.ps1` as `settings.json`, together with a team `mcp.json` and shared skills. Everyone starts with the same configuration. For your IT: the zip contains a CycloneDX SBOM (`PLPilot.cdx.json`) for Dependency-Track.'}
							/>
						</p>
						<a
							href={doc('README.md#configuration')}
							class="mt-3 inline-flex items-center gap-1.5 text-sm font-medium text-brand-600 hover:text-brand-700 dark:text-brand-400 dark:hover:text-brand-300"
						>
							Configuration guide
							<Icon name="chev" class="size-3.5" />
						</a>
					</div>
				</aside>
			</div>
		</div>
	</section>

	<!-- About -->
	<section aria-labelledby="about" class="mx-auto max-w-3xl px-4 py-24 text-center sm:px-6">
		<p class="font-mono text-sm text-brand-600 dark:text-brand-400">-- why</p>
		<h2
			id="about"
			class="mt-2 text-3xl font-semibold tracking-tight text-balance text-neutral-950 dark:text-white"
		>
			Made by a PL/SQL developer, for PL/SQL developers
		</h2>
		<p class="mt-5 text-lg leading-relaxed text-pretty text-neutral-600 dark:text-neutral-400">
			“As a PL/SQL developer by day I was bothered by the lack of a good agentic coding tool for
			PL/SQL Developer.” PL/Pilot is the result. Issues and pull requests are welcome.
		</p>
		<div class="mt-8 flex flex-wrap justify-center gap-3">
			<a
				href={DOWNLOAD_URL}
				class="inline-flex h-11 items-center gap-2 rounded-lg bg-brand-600 px-5 font-medium text-white shadow-sm transition-colors hover:bg-brand-700 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-600"
			>
				<Icon name="insert" class="size-4" />
				Download
			</a>
			<a
				href={REPO_URL}
				class="inline-flex h-11 items-center gap-2 rounded-lg border border-neutral-300 px-5 font-medium text-neutral-900 transition-colors hover:border-neutral-400 hover:bg-neutral-50 dark:border-neutral-700 dark:text-white dark:hover:border-neutral-600 dark:hover:bg-neutral-900"
			>
				<GitHubMark class="size-4" />
				Star on GitHub
			</a>
		</div>
		<p class="mt-8 text-sm text-neutral-500">
			For full transparency: almost all of the code was written by Claude Code — the architecture,
			the direction and the testing are human.
		</p>
	</section>
</main>

<Footer />
