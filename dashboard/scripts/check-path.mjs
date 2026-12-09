import { fileURLToPath } from 'node:url'
import { dirname, resolve } from 'node:path'

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..')

if (root.includes('#')) {
  console.error(`
The dashboard is in a folder whose path contains "#":
  ${root}

Vite cannot load files from such a path. Either move the repository to a folder without "#",
or map the parent folder to a drive letter and run from there, for example on Windows:

  subst A: "${dirname(dirname(root))}"
  cd A:\\${root.split(/[\\/]/).slice(-2).join('\\')}
  npm run dev
`)
  process.exit(1)
}
