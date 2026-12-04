// Run by the package workflow against the installed program: Deducer.exe --selftest <folder> --script smoke.js
// A fresh install has no game and no key, so the first-run screen must show, with no error banner.
const fail = (what) => { throw new Error(what) }
await until(() => document.querySelector('form h1'), 60000).catch(() => fail('the first-run screen did not show'))
const status = await api('status')
if (status.ready || !status.setup) fail('status should ask for setup: ' + JSON.stringify(status))
if ([...document.querySelectorAll('main div')].some((d) => d.className.includes('bg-rose-950'))) fail('an error banner is showing')
if (!document.querySelector('nav img[src="icon.svg"]')?.complete) fail('the logo did not load')
const setup = await api('setup')
if ('aesKey' in setup) fail('setup must not send a key back')
for (const route of ['files', 'models']) if ((await fetch('api/' + route)).status !== 503) fail(route + ' should wait for setup')
await shot('first-run')
log('smoke test passed')
