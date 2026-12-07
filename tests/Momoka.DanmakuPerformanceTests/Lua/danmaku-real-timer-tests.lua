-- Actual shipped mp.add_timeout / timer kill/resume; synthetic paused canvas, no native media.
local checks, samples = {}, {}
local started = fixture_native_get_time()
local rebuild_total, actual_rebuild = 0, rebuild
rebuild = function(...) rebuild_total = rebuild_total + 1; return actual_rebuild(...) end
local function check(name, action)
    local ok, failure = pcall(action)
    checks[#checks + 1] = {name=name,passed=ok,detail=ok and '' or tostring(failure)}
end
local function require_true(value, message) if not value then error(message or 'assertion failed') end end
local function load_synthetic()
    fixture_properties = {pause=true,['time-pos']=1}
    fixture_canvas = {1280,720}
    fixture_fire('start-file'); fixture_fire('file-loaded')
    fixture_call('momoka-danmaku-begin', tostring(serial),'1',utils.format_json({show=true}))
    fixture_call('momoka-danmaku-chunk', tostring(serial),'1',utils.format_json({{time=0,mode=1,color=16777215,text='合成弹幕'}}))
    fixture_call('momoka-danmaku-commit', tostring(serial),'1')
end
local function finish()
    if fixture_inject_failure then check('native-timer harness injected failure is not a pass', function() error('intentional failing assertion') end) end
    fixture_fire('end-file')
    fixture_native_command('script-message','perf-fixture-result',utils.format_json({
        completed=true,checks=checks,runtime=jit and jit.version or _VERSION,
        elapsed_seconds=fixture_native_get_time()-started,actual_timer_loop=true,samples=samples}))
end
local function check_motion_timers()
    load_synthetic()
    fixture_properties['time-pos'] = 0
    local interval, count, max_draws = 1 / 60, 0, 0
    local original_callback, original_render = timer.cb, render
    local phases, reference_phases, late = {}, {}, nil
    local origin, reference_origin, reference_count, reference
    local function busy(seconds)
        local until_at = fixture_native_get_time() + seconds
        while fixture_native_get_time() < until_at do end
    end
    local function phase_error(deadline, anchor)
        local slot = math.floor((deadline - anchor) / interval + 0.5)
        return math.abs(deadline - anchor - slot * interval)
    end
    local function p95(values)
        local ordered = {}
        for _, value in ipairs(values) do ordered[#ordered + 1] = value end
        table.sort(ordered)
        return ordered[math.max(1, math.ceil(#ordered * 0.95))] or 0
    end
    render = function(...)
        count = count + 1
        -- Exercise work inside the real production callback, including one missed batch.
        busy(count == 16 and 0.122 or 0.002)
        fixture_properties['time-pos'] = fixture_native_get_time() - origin
        return original_render(...)
    end
    local function complete(failure)
        timer:kill()
        if reference then reference:kill() end
        timer.cb, render = original_callback, original_render
        check('Actual animation timer: dispatched callbacks complete without Lua failure', function()
            require_true(not failure, tostring(failure))
            require_true(count == 48 and #phases == 48, 'actual callback sequence did not complete')
        end)
        check('Actual animation timer: two millisecond render work does not accumulate display-grid drift', function()
            -- Inspect real native timer deadlines, not scheduler arrival times. A loose
            -- percentile tolerates a preemption between get_time and native rearming.
            require_true(p95(phases) < 0.001, 'P95 future deadline lost the display grid: ' .. tostring(p95(phases)))
        end)
        check('Actual animation timer: a long stall draws once and skips to one future display slot', function()
            require_true(max_draws == 1 and late and late.draws == 1, 'actual callback replayed multiple frames')
            require_true(late.remaining > 0 and late.remaining <= interval + 0.002,
                'long stall retained a past deadline or delayed another full interval')
            require_true(late.phase < 0.001, 'long stall shifted the future display grid')
        end)
        samples[#samples + 1] = {scenario='Actual Lua timers / 48 callbacks / 2ms render work / one 122ms stall',
            callbacks=count,deadline_phase_p95_ms=p95(phases)*1000,
            uncorrected_reference_callbacks=reference_count,uncorrected_deadline_phase_p95_ms=p95(reference_phases)*1000,
            late=late,measurement_scope='Native Lua timer deadlines; synthetic media, no GPU or screen proof'}
        finish()
    end
    timer.cb = function()
        local requests = #fixture_async_requests
        local ok, failure = pcall(original_callback)
        if not ok then complete(failure); return end
        local after, deadline = fixture_native_get_time(), timer.next_deadline
        local draws = #fixture_async_requests - requests
        max_draws = math.max(max_draws, draws)
        phases[#phases + 1] = phase_error(deadline, origin)
        if count == 16 then late = {draws=draws,remaining=deadline-after,phase=phases[#phases]} end
        if count >= 48 then complete() end
    end
    origin = fixture_native_get_time()
    fixture_properties.pause = false
    fixture_observers.pause()
    -- sync_timer renders immediately while resuming; measure periodic dispatches only.
    count = 0
    origin = timer.next_deadline - interval
    reference_count = 0
    reference = fixture_native_add_periodic_timer(interval, function()
        reference_count = reference_count + 1
        busy(0.002)
        reference_phases[#reference_phases + 1] = phase_error(reference.next_deadline, reference_origin)
    end)
    reference_origin = reference.next_deadline - interval
end
check('PERF-07 actual Lua timer: paused resize queues exactly one one-shot, animation remains stopped', function()
    load_synthetic()
    require_true(not timer:is_enabled(), 'paused animation timer is active')
    rebuild_total = 0
    for index=1,10 do fixture_canvas[1]=1280+index*4; fixture_observers['osd-dimensions']() end
    require_true(rebuild_total == 0 and resize_timer:is_enabled(), 'resize was not deferred')
end)
fixture_native_add_timeout(0.30, function()
    check('PERF-07 actual Lua timer: settled resize runs once and follows final canvas while paused', function()
        require_true(rebuild_total == 1 and pending_resize == nil and width == 1320, 'real timeout failed to settle')
        require_true(not timer:is_enabled() and overlay.res_x == 1320)
    end)
    fixture_canvas[1]=1500; fixture_observers['osd-dimensions']()
    local old = resize_timer
    fixture_fire('start-file'); fixture_fire('file-loaded')
    local before = rebuild_total
    fixture_native_add_timeout(0.25, function()
        check('PERF-07 actual Lua timer: file boundary kills stale one-shot without touching successor', function()
            require_true(not old:is_enabled() and rebuild_total == before and #comments == 0 and overlay.removed)
        end)
        check_motion_timers()
    end)
end)
