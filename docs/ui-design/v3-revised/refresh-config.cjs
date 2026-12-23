// Run with Node from this folder to rebuild the local read-only preview.
// Only the named display fields below may leave the source files.
const fs = require('node:fs');
const path = require('node:path');
const root = path.resolve(__dirname, '../../..');
const sources = [
  ['package', '发版包 · 生产环境', 'publish-packages/PlantUMESReleaseConsole_V1.0.2/Config'],
  ['project', '项目根目录', 'Config']
];

function readConfig(dir, name) {
  const text = fs.readFileSync(path.join(root, dir, name), 'utf8').replace(/^\uFEFF/, '');
  // Preserve quoted strings, including # and // in paths and patterns.
  const clean = text.replace(/"(?:\\.|[^"\\])*"|#.*|\/\/.*|\/\*[\s\S]*?\*\//gm, s => s.startsWith('"') ? s : '')
    .replace(/"(?:\\.|[^"\\])*"|,(?=\s*[}\]])/g, s => s === ',' ? '' : s);
  return JSON.parse(clean);
}
const value = input => typeof input === 'string' ? input.trim() : '';
const identifier = input => /^[\p{L}\p{N}_.#$-]+$/u.test(value(input)) ? value(input) : '';
const host = input => /^[a-zA-Z0-9.-]+$/.test(value(input)) ? value(input) : '';
const number = (input, fallback) => Number.isSafeInteger(input) && input >= 0 ? input : fallback;
const filePath = input => {
  const file = value(input);
  if (!/^(?:[A-Za-z]:[\\/]|\/(?!\/))/.test(file) || /[;=@\r\n?#]/.test(file)) return '';
  return file.replace(/([\\/](?:users|home)[\\/])[^\\/]+/ig, '$1…');
};
const list = input => Array.isArray(input) ? input.map(identifier).filter(Boolean) : [];

function databaseView(data) {
  const names = { oracle: 'Oracle', mysql: 'MySQL', sqlserver: 'SQL Server', 'sql-server': 'SQL Server',
    mssql: 'SQL Server', vastbase: 'Vastbase', vastbaseg100: 'Vastbase' };
  let type = value(data.provider).toLowerCase() || 'oracle';
  let address = host(data.host);
  let port = number(data.port, 1521);
  let database = identifier(data.database);
  if (!value(data.host) && data.oracleUrl) {
    const m = /^(?:jdbc:oracle:thin:@)?(?:\/\/)?([a-z0-9.-]+):(\d{1,5})\/([a-z0-9._$#-]+)$/i.exec(value(data.oracleUrl));
    if (m) {
      type = 'oracle';
      address = m[1];
      port = Number(m[2]);
      database = m[3];
    }
  }
  return {
    provider: Object.hasOwn(names, type) ? names[type] : '',
    host: address, port, database, program: identifier(data.programName ?? 'MESClient')
  };
}

function projectView([id, label, dir]) {
  const release = readConfig(dir, 'release.config');
  const db = readConfig(dir, 'database.config');
  const { env = {}, frontend = {}, backend = {} } = release.build || {};
  const version = release.versionUpdate || {};
  const remote = release.remote || {};
  const local = fs.existsSync(path.join(root, dir, 'release.local.config'));
  const overrides = local ? readConfig(dir, 'release.local.config').remote || {} : {};
  // Follow ReleaseConfig.MergeRemote for a local server list and timing defaults.
  const defaults = { stopWaitSeconds: 20, startWaitSeconds: 60, connectTimeoutSeconds: 30, operationTimeoutSeconds: 300 };
  const seconds = key => {
    const override = local ? number(overrides[key], defaults[key]) : 0;
    return override > 0 ? override : number(remote[key], defaults[key]);
  };
  const entries = overrides.servers?.length ? overrides.servers : remote.servers;
  const servers = entries?.length ? entries : [{
    name: 'default', ssh: overrides.ssh?.host ? overrides.ssh : remote.ssh,
    server: overrides.server?.buildPath ? overrides.server : remote.server
  }];
  const zip = identifier(local ? overrides.updateFileName ?? 'PlantUMesClient.ZIP' : '') ||
    identifier(remote.updateFileName ?? 'PlantUMesClient.ZIP');
  const pattern = value(version.versionRegex);
  return {
    id, label, dir: dir.replaceAll('/', '\\'), local,
    db: databaseView(db),
    servers: servers.map(({name, serviceName, ssh = {}, server = {}}) => ({
      name: identifier(name) || host(ssh.host), host: host(ssh.host), port: number(ssh.port, 22),
      service: identifier(serviceName), path: filePath(server.buildPath)
    })),
    deploy: { zip, stop: seconds('stopWaitSeconds'), start: seconds('startWaitSeconds'),
      connect: seconds('connectTimeoutSeconds'), operation: seconds('operationTimeoutSeconds') },
    build: {
      work: filePath(release.workDir), tool: identifier(release.codeUpdateTool ?? 'svn').toUpperCase(),
      solution: filePath(frontend.solutionPath), frontend: filePath(frontend.buildOutputDir),
      pom: filePath(backend.pomPath), backend: filePath(backend.buildOutputDir),
      msbuild: filePath(env.msbuild), jdk: filePath(env.jdk), maven: filePath(env.mvn)
    },
    version: {
      file: filePath(version.searchFile), prefix: identifier(version.replacementPrefix),
      pattern: /[;=@:\r\n]/.test(pattern) ? '' : pattern,
      files: list(frontend.defaultReplaceFiles), ignore: list(frontend.ignoreModules)
    }
  };
}

try {
  const data = sources.filter(([, , dir]) => fs.existsSync(path.join(root, dir, 'release.config'))).map(projectView);
  if (!data.length) throw new Error();
  const json = JSON.stringify({ generated: new Date().toISOString(), sources: data }, null, 2)
    .replaceAll('<', '\\u003c').replaceAll('>', '\\u003e');
  fs.writeFileSync(path.join(__dirname, 'config.local.js'), 'window.releaseViewData = ' + json + ';\n');
  console.log('已生成只读快照，配置来源共 ' + data.length + ' 组。');
} catch {
  console.error('未能更新快照，请检查配置文件路径和 JSON 格式。');
  process.exitCode = 1;
}

