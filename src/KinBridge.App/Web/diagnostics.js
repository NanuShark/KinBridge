function diagnosticsLayout(apps,d={}){
    const tb=d.taskbar||{}, logs=d.recentKinBarLogs||[], partials=d.partialDownloads||[]
    const kv=(key,value,cls='')=>`<div class="diag-kv"><span>${esc(key)}</span><b class="${cls}">${esc(value??'—')}</b></div>`
    const toggle=(id,title,hint,content,icon='',tone='')=>
        `<details id="diag-${id}"><summary>${icon?ic(icon,19):''}<b>${esc(title)}</b>
            <small class="${tone}">${esc(hint)}</small>${ic('chevron',16)}</summary>
            <div class="diag-body">${content}</div></details>`
    const onOff=value=>value?'On':'Off'
    const peers=apps.filter(a=>a.running)
    const tiles=apps.map((a,i)=>{
        const failed=a.running&&a.pingOk===false
        const status=!a.running?(a.installed?'Offline':'Not installed'):failed?'Ping failed':'Connected'
        const time=a.running&&a.pingOk&&a.pingMs!=null?` · ${esc(a.pingMs)} ms`:''
        const version=(a.installed||a.running)&&a.version?'v'+esc(a.version):''
        return `<div class="diag-app"><img src="${pics[i]}" width="43" height="43" alt="">
            <div><b>${esc(a.name)}</b> <small>${version}</small>
            <div class="tag ${failed?'warn':a.running?'':'inactive'}">${status}${time}</div></div></div>`
    }).join('')
    const connections=kv('KinBridge pipe',d.selfPipeName)+kv('Active peers',d.activePeerCount??peers.length)+
        kv('Last ping',d.lastPing||'Not pinged')+
        peers.map(a=>kv(a.name,[a.pid!=null?'PID '+a.pid:'',a.pipe].filter(Boolean).join(' · ')||'—')).join('')+
        (d.lastPipeError?kv('Last pipe error',d.lastPipeError,'warn'):'')
    const ping=d.lastPing&&d.lastPing!=='Not pinged'?'Last ping · '+d.lastPing:'Not pinged yet'
    const listener=d.selfPipeListening==null?'Listener unknown':d.selfPipeListening?'Listening':'Listener stopped'
    const taskbarWarning=tb.needsAttention||tb.markedHidden&&!tb.guardianActive
    const taskbarStatus=tb.needsAttention?'Hidden without KinBar Guardian'
        :taskbarWarning?'Recovery marker set without KinBar Guardian'
        :tb.hiddenTaskbars&&tb.guardianActive?'Managed by KinBar Guardian'
        :tb.visibleTaskbars?'Visible on '+tb.visibleTaskbars+(tb.visibleTaskbars===1?' display':' displays')
        :tb.summary||'Status unavailable'
    const taskbarDetails=kv('Windows taskbars',(tb.visibleTaskbars??0)+' visible · '+(tb.hiddenTaskbars??0)+' hidden')+
        kv('KinBar Guardian',tb.guardianActive?'Active':'Inactive')+
        kv('Recovery marker',tb.markedHidden?'Set':'Clear',taskbarWarning?'warn':'')+kv('Status',tb.summary)
    const updater=kv('Install mode',d.installedManager?'Installed':'Portable')+kv('Trust mode',d.trustMode)+
        kv('Automatic checks',onOff(d.autoCheck))+kv('Automatic installation',onOff(d.autoInstall))+
        kv('Last check',d.lastCheck||'Not checked')+kv('Status',d.updateStatus)+
        kv('Staged update',d.hasStagedUpdate?'Ready to install':'None')+
        kv('Resumable downloads',partials.length)+partials.map(p=>kv(p.fileName,(p.bytes/1e6).toFixed(2)+' MB')).join('')
    const ram=d.workingSetMb!=null?d.workingSetMb.toFixed(1)+' MB':'—'
    const version=d.version||state.version
    const system=kv('KinBridge version',version)+kv('Operating system',d.osVersion)+kv('Process RAM',ram)+
        kv('Data folder',d.dataDirectory)+kv('Tray mode',onOff(d.trayMode))+kv('Coordinated startup',onOff(d.coordinatedStartup))+
        (d.coordinatedStartup?kv('Startup apps',d.staggeredApps?.join(', ')||'None'):'')
    const log=`<pre class="diag-log" tabindex="0" aria-label="Recent KinBar log entries">${esc(logs.join('\n')||'No recent KinBar log entries.')}</pre>`
    return `<section class="box diag-connections">
        <div class="between"><h2>App connections</h2>
            <span class="tag ${d.selfPipeListening?'':'warn'}">${listener}</span></div>
        <div class="diag-apps">${tiles}</div>
        ${toggle('connections','Connection details',d.lastPipeError?'Last error recorded':ping,connections,'',d.lastPipeError?'warn':'')}
    </section>
    <section class="box diag-taskbar ${taskbarWarning?'attention':''}">
        <div class="between">
            <div class="row"><span class="diag-shield">${ic(taskbarWarning?'warning':'check',24)}</span>
                <div><h2>Windows taskbar</h2><p>${esc(taskbarStatus)}</p></div></div>
            ${btn('Restore Windows taskbar',"send('restoreTaskbar')",taskbarWarning?'primary':'')}
        </div>
        ${toggle('taskbar','Recovery details',tb.guardianActive?'Guardian active':'Guardian inactive',taskbarDetails)}
    </section>
    <section class="diag-more">
        <div class="sub between"><h2>Technical details</h2>${btn('Open CoreKin folder',"send('openDataFolder')",'quiet','arrow')}</div>
        <div class="box">
            ${toggle('updates','Updater & downloads',d.hasStagedUpdate?'Ready to install':d.updateStatus||'Not checked',updater,'Updates')}
            ${toggle('system','System',[version?'KinBridge v'+version:'',ram].filter(Boolean).join(' · '),system,'monitor')}
            ${toggle('log','KinBar log',logs.length===1?'1 recent entry':logs.length+' recent entries',log,'log')}
        </div>
    </section>`
}
