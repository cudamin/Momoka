-- 「脚本晚于文件打开才启动」的专项用例：production 末尾的兜底必须补正整数序号并主动握手。
local checks = {}
local function check(name, callback)
    local ok, error = pcall(callback)
    checks[#checks + 1] = {name = name, passed = ok, detail = ok and '' or tostring(error)}
end
local function require_true(value, message) if not value then error(message or 'assertion failed') end end
local function call(name, ...) fixture_messages[name](...) end

check('late script startup repairs the serial and accepts a render transfer', function()
    require_true(serial == 1 and loaded, 'startup fallback did not claim the already open file')
    require_true(#fixture_commands == 1 and fixture_commands[1][2] == 'momoka-danmaku-ready'
        and fixture_commands[1][3] == '1', 'startup fallback did not announce a positive serial')
    local value = {show = true, opacity = 70, fontSize = 36, speed = 1, area = 50, density = 40}
    call('momoka-danmaku-begin', tostring(serial), '1', utils.format_json(value))
    call('momoka-danmaku-chunk', tostring(serial), '1',
        utils.format_json({{time = 0, text = '晚装渲染', mode = 1, color = 16777215}}))
    call('momoka-danmaku-commit', tostring(serial), '1')
    require_true(#layout == 1 and fixture_commands[#fixture_commands][2] == 'momoka-danmaku-loaded',
        'startup fallback serial cannot accept a transfer')
    fixture_properties['time-pos'] = 0
    render()
    require_true(overlay.data:find('晚装渲染', 1, true), 'startup fallback cannot render')
end)
fixture_native_command('script-message', 'fixture-result', utils.format_json(checks))
