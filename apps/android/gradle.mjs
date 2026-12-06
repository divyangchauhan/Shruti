import { spawnSync } from "node:child_process";

const tasks = {
  build: [":app:assembleDebug"],
  test: [":app:lintDebug"],
};

const [target] = process.argv.slice(2);
if (!Object.hasOwn(tasks, target) || process.argv.length !== 3) {
  console.error("Usage: node gradle.mjs build|test");
  process.exit(2);
}

const args = tasks[target];
const result = process.platform === "win32"
  ? spawnSync("cmd.exe", ["/d", "/c", ".\\gradlew.bat", ...args], { stdio: "inherit" })
  : spawnSync("./gradlew", args, { stdio: "inherit" });

if (result.error) console.error(result.error.message);
process.exit(result.status ?? 1);
