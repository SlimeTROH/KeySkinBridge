// Mirror only an already signed stable release. No private signing key in CI.
import { readFileSync, writeFileSync, mkdirSync, mkdtempSync, lstatSync } from 'node:fs';
import { join, dirname } from 'node:path';
import { tmpdir } from 'node:os';
import { createHash, createPublicKey, verify } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { setTimeout as wait } from 'node:timers/promises';
import { fileURLToPath } from 'node:url';

const env=process.env;
const repo='SlimeTROH/ManiaBridge';
const api='https://api.cnb.cool/'+repo+'/-/releases';
const site='https://cnb.cool/'+repo;
const [mode,dir,tag]=process.argv.slice(2);
const hash=b=>createHash('sha256').update(b).digest('hex');
function check(ok,msg){if(!ok)throw new Error(msg);}
function parse(raw) {
    check(raw.length<131072,'Oversized manifest');
    const xml=readFileSync(fileURLToPath(new URL('../../src/UpdateKey.txt',import.meta.url)),'utf8');
    const field=name=>Buffer.from(xml.split('<'+name+'>')[1].split('</'+name+'>')[0],'base64').toString('base64url');
    const key=createPublicKey({key:{kty:'RSA',n:field('Modulus'),e:field('Exponent')},format:'jwk'});
    const envelope=JSON.parse(raw);
    const bytes=Buffer.from(envelope.Payload,'base64');
    check(verify('RSA-SHA256',bytes,key,Buffer.from(envelope.Signature,'base64')),'Invalid manifest signature');
    const p=JSON.parse(bytes);
    check(p.Id==='KeySkinBridge/windows/stable/1' && /^\d+\.\d+\.\d+$/.test(p.Version) &&
        p.Serial>0 && p.Serial<Date.now()/1000+86400 && p.Expires>p.Serial,'Invalid manifest fields');
    return p;
}
function load() {
    check(/^v\d+\.\d+\.\d+$/.test(tag),'Invalid tag');
    const raw=readFileSync(join(dir,'stable.json')), p=parse(raw);
    check('v'+p.Version===tag && p.Expires>Date.now()/1000,'Mismatched or expired release');
    check(p.Target.File==='MalodyKeyBridge.exe' && p.Full.File==='update.zip' && p.Patches.length<=3,'Invalid package');
    const files=new Map();
    for(const a of [p.Target,p.Full,...p.Patches]){
        check(/^(MalodyKeyBridge\.exe|update\.zip|delta-[a-f0-9]{64}\.bin)$/.test(a.File),'Invalid filename');
        const b=readFileSync(join(dir,a.File));
        check(a.Size===b.length && hash(b)===a.Sha256,'Hash mismatch: '+a.File);
        files.set(a.File,b);
    }
    console.log('Signature and '+files.size+' artifacts verified for '+tag);
    return {p,files,raw};
}
async function request(url,options={},missing=false) {
    const res=await fetch(url,{...options,redirect:options.headers?.Authorization?'error':options.redirect??'follow',signal:AbortSignal.timeout(60000)});
    if(missing && res.status===404)return null;
    check(res.ok,'HTTP '+res.status+' on '+new URL(url).hostname);
    return res;
}
async function confirm(url,bytes) {
    for(let i=0;i<5;i++){
        try {
            const response=await request(url);
            if(hash(Buffer.from(await response.arrayBuffer()))===hash(bytes))return;
        }catch{}
        await wait(2500*(i+1));
    }
    throw new Error('Public download did not match: '+url);
}
async function cnb({p,files,raw}){
    check(env.KSB_CNB===repo && env.CNB_TOKEN,'Set CNB_TOKEN and KSB_CNB first');
    const place=mkdtempSync(join(tmpdir(),'ksb-'));
    const ask=join(place,'ask.sh');
    writeFileSync(ask,'#!/bin/sh\ncase "$1" in *Username*) echo cnb;; *) printf "%s\\n" "$CNB_TOKEN";; esac\n',{mode:0o700});
    const cwd=join(place,'repo');
    mkdirSync(cwd);
    const git=(...args)=>execFileSync('git',['-c','credential.helper=','-c','core.hooksPath=/dev/null',...args],{
        cwd,encoding:'utf8',env:{...env,GIT_ASKPASS:ask,GIT_TERMINAL_PROMPT:'0'}
    }).trim();
    git('init','--quiet','--object-format=sha1','-b','updates');
    git('config','user.name','KeySkinBridge Release');
    git('config','user.email','github-actions[bot]@users.noreply.github.com');
    git('remote','add','origin',site);
    const prior=git('ls-remote','--heads','origin','refs/heads/updates');
    if(prior) {
        git('fetch','--depth=1','origin','updates');
        git('checkout','--detach','FETCH_HEAD');
        const oldIndex=lstatSync(join(cwd,'stable.json'),{throwIfNoEntry:false});
        if(oldIndex){
            check(oldIndex.isFile() && oldIndex.size<131072,'Invalid update index');
            const old=parse(readFileSync(join(cwd,'stable.json')));
            const cmp=p.Version.split('.').map((n,i)=>Number(n)-Number(old.Version.split('.')[i])).find(n=>n!==0)??0;
            check(old.Serial<=p.Serial && (cmp>0 || (cmp===0 && old.Target.Sha256===p.Target.Sha256)),'Refusing a stale or conflicting release');
        }
    } else {
        writeFileSync(join(cwd,'README.md'),'# KeySkinBridge\n\nWindows 皮肤转换器的国内更新镜像。\n\n[源码与反馈](https://github.com/SlimeTROH/KeySkinBridge)\n');
        git('add','README.md');git('commit','-m','Initialize the KeySkinBridge update index');
        git('push','origin','HEAD:refs/heads/updates');
    }
    const auth={Authorization:'Bearer '+env.CNB_TOKEN,Accept:'application/vnd.cnb.api+json','Content-Type':'application/json'};
    const post=(url,data)=>request(url,{headers:auth,method:'POST',body:JSON.stringify(data)});
    let release=await request(api+'/tags/'+tag,{headers:auth},true);
    if(!release)release=await post(api,{tag_name:tag,name:'KeySkinBridge '+tag,body:p.Notes,target_commitish:git('rev-parse','HEAD'),draft:false,prerelease:false,make_latest:'true'});
    const {id}=await release.json();
    check(id && /^[a-zA-Z0-9_-]{1,128}$/.test(String(id)),'Invalid CNB Release response');
    files.set('stable.json',raw);
    for(const [file,bytes]of files){
        const asset=site+'/-/releases/download/'+tag+'/'+file;
        const {upload_url,verify_url}=await (await post(api+'/'+id+'/asset-upload-url',{asset_name:file,size:bytes.length,ttl:0,overwrite:true})).json();
        const verifyAt=new URL(verify_url,api+'/');
        check(verifyAt.origin==='https://api.cnb.cool' && verifyAt.pathname.toLowerCase().startsWith('/'+repo.toLowerCase()+'/-/releases/'+String(id).toLowerCase()+'/asset-upload-confirmation/'),'Invalid confirmation URL');
        check(new URL(upload_url).protocol==='https:','Invalid upload endpoint');
        await request(upload_url,{method:'PUT',body:bytes,redirect:'error'});
        await request(verifyAt,{headers:auth,method:'POST'});
        await confirm(asset,bytes);
        console.log('Verified CNB asset '+file);
    }
    writeFileSync(join(cwd,'stable.json'),raw);
    git('add','stable.json');
    if(git('diff','--cached','--name-only')){
        git('commit','-m','Promote '+tag+' after download verification');
        git('push','origin','HEAD:refs/heads/updates');
    }
    await confirm(site+'/-/git/raw/updates/stable.json',raw);
}
async function pages({p,files,raw}){
    const host=env.KSB_PAGES_HOST;
    check(p.Pages===host && /^[a-z0-9-]+\.pages\.dev$/.test(host) && /^[a-z0-9-]+$/.test(env.KSB_PAGES),'Pages site does not match the signed manifest');
    const root=mkdtempSync(join(tmpdir(),'ksb-pages-'));
    const bucket=join(root,tag);
    mkdirSync(bucket);
    for(const [n,b]of files)writeFileSync(join(bucket,n),b);
    writeFileSync(join(root,'stable.json'),raw);
    writeFileSync(join(root,'_headers'),'/stable.json\n  Cache-Control: no-store\n');
    writeFileSync(join(root,'index.html'),'<meta charset="utf-8"><title>KeySkinBridge</title><a href="https://github.com/SlimeTROH/KeySkinBridge/releases/latest">KeySkinBridge · 最新版本</a>');
    const windows=process.platform==='win32';
    const npx=windows?[join(dirname(process.execPath),'node_modules','npm','bin','npx-cli.js')]:[];
    execFileSync(windows?process.execPath:'npx',[...npx,'--yes','wrangler@4.177.0','pages','deploy',root,
        '--project-name',env.KSB_PAGES,'--branch','main'],{stdio:'inherit',cwd:root,env:{...env,WRANGLER_SEND_METRICS:'false'}});
    for(const [name,b]of files)await confirm('https://'+host+'/'+tag+'/'+name,b);
    await confirm('https://'+host+'/stable.json',raw);
}
try {
    const bundle=load();
    if(mode==='cnb')await cnb(bundle);
    else if(mode==='pages')await pages(bundle);
    else check(mode==='verify','Use verify, cnb or pages');
} catch(e) {
    console.error(String(e.message).replace(/https?:\S+/g,'[url]'));
    process.exitCode=1;
}
