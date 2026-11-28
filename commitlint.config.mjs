/** @type {import('@commitlint/types').UserConfig} */
export default {
  extends: ['@commitlint/config-conventional'],
  // Release commits carry the generated notes in their body, whose lines can run past the limit.
  ignores: [(message) => message.startsWith('chore(release):')],
};
