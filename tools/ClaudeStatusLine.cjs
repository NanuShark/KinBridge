// Claude Code status line. Keep only quota percentages and reset timestamps.
const fs = require('node:fs');
const path = require('node:path');
const limits = JSON.parse(fs.readFileSync(0, 'utf8')).rate_limits ?? {};
const windows = {};
const labels = [];
for (const [key, period] of [['five_hour', '5h'], ['seven_day', '7d']]) {
    const {used_percentage, resets_at} = limits[key] ?? {};
    if (!Number.isFinite(used_percentage) || !Number.isSafeInteger(resets_at)) continue;
    windows[key] = {used_percentage, resets_at};
    labels.push(`${period} ${Math.round(100 - used_percentage)}% left`);
}
const folder = path.join(process.env.LOCALAPPDATA, 'CoreKin', 'KinBar');
fs.mkdirSync(folder, {recursive: true});
fs.writeFileSync(path.join(folder, 'claude-limits.json'), JSON.stringify(windows));
console.log(labels.join(' | ') || 'Claude Code');
