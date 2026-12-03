Shader "Borough/Streetscape"
{
    Properties {
        [NoScaleOffset] _BDScans ("Street surface atlas", 2D) = "white" {}
        [NoScaleOffset] _BDNormals ("Street normals and roughness", 2D) = "bump" {}
        [HideInInspector] _BDMarking ("Road paint", Float) = 0
        [HideInInspector] _BDLegacyRoof ("Untagged building tops", Float) = 0
        [HideInInspector] _BDShopInterior ("Display interior mesh", Float) = 0
        [NoScaleOffset] _BDTurf ("Lawn", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_fwdbase nolightmap nodirlightmap nodynlightmap novertexlight
            #include "UnityCG.cginc"
            #include "AutoLight.cginc"
            #include "Lighting.cginc"
            #include "NightLighting.cginc"
            #include "DampStreetLighting.cginc"
            samplerCUBE _BDStreetProbe;float _BDProbeWeight, _BDBrokenLamp;
            sampler2D _BDScans,_BDNormals,_BDTurf;float _BDClassic, _BDLegacyRoof, _BDMarking, _BDShopInterior;
            #define _BDNatural (1-_BDClassic)
            float4 _BDVehicleCenters[2],_BDVehicleAxes[2],_BDVehicleDents[2];
            struct Input { float4 vertex:POSITION; float3 normal:NORMAL; float4 color:COLOR; float2 uv:TEXCOORD0; };
            struct Output { float4 pos:SV_POSITION; float3 p:TEXCOORD0; float3 n:TEXCOORD1; float2 uv:TEXCOORD2; float4 color:COLOR; SHADOW_COORDS(3) };
            Output vert(Input v) {
                Output o;
                if((int)round(v.color.a*255)==26){
                    float phase=v.uv.x;
                    float gust=saturate(sin(_Time.y*.57+phase)+.43*sin(_Time.y*.83+phase*2.7)-.24);
                    v.vertex.xz+=float2(.22,.11)*gust*gust;
                    v.vertex.y+=gust*(.027+v.uv.y*sin(_Time.y*2.3+phase)*.55);
                }
                o.pos=UnityObjectToClipPos(v.vertex);
                o.p=mul(unity_ObjectToWorld,v.vertex).xyz;
                o.n=UnityObjectToWorldNormal(v.normal);
                o.uv=v.uv; o.color=v.color;
                TRANSFER_SHADOW(o);
                return o;
            }
            float hash(float2 p) { return frac(sin(dot(p,float2(13.63,97.47)))*4375.41); }

            // The wrapped asphalt gutter is eight texels. At grazing angles the
            // atlas filter can reach the neighbouring bright tiles. Attenuate
            // undersampled detail and bound the remaining anisotropic taps.
            float asphaltDetail(inout float2 dx,inout float2 dy){
                float2 resolution=float2(2048,1024);
                float footprint=length((abs(dx)+abs(dy))*resolution);
                float safeScale=min(1,4/max(1,footprint));
                dx*=safeScale;
                dy*=safeScale;
                return 1-smoothstep(4,16,footprint);
            }
            float boxMask(float2 p,float2 lo,float2 hi,float2 aa) {
                float2 m=smoothstep(lo-aa,lo+aa,p)*(1-smoothstep(hi-aa,hi+aa,p));
                return m.x*m.y;
            }
            // Roof codes match roof_forms.py. Keep courses level along a pitch and preserve the
            // building's surveyed pigment under the smaller variations in grain and relief.
            void roofSurface(int finish,float3 pos,inout float3 n,inout float3 c,out float roughness){
                float slope=length(n.xz);
                float2 uv=pos.xz;
                if(slope>.12){
                    float2 along=float2(-n.z,n.x)/slope;
                    uv=float2(dot(pos.xz,along),pos.y/slope);
                }
                bool shingle=finish==27 || finish==124;
                float2 unit=uv/(shingle?float2(.32,.15):finish==122?float2(.21,.32):
                    finish==121?float2(.5,3.6):finish==123?float2(3.6,3.6):
                    finish==126?float2(.9,1.4):float2(1.,6.));
                float2 footprint=fwidth(unit);
                if(shingle)unit.x+=.5*fmod(abs(floor(unit.y)),2.);
                float2 phase=frac(unit);
                float2 edge=min(phase,1.-phase);
                float2 seams=(1.-smoothstep(.003,.02+footprint,edge))*(1.-smoothstep(.15,.65,footprint));
                float smallDetail=1.-smoothstep(.18,.8,max(footprint.x,footprint.y));
                float piece=(hash(floor(unit))-.5)*smallDetail;
                // Use the existing scanned aggregate for mineral surfaces and wood grain for shakes.
                float2 repeat=finish==124 || finish==125?uv*float2(1.8,.52):uv*.68;
                float2 stride=float2(496./2048.,496./1024.);
                float2 tileOrigin=finish==124 || finish==125?float2(.75,0.):finish==123?float2(.25,.5):float2(0.,.5);
                float2 coord=tileOrigin+float2(8./2048.,8./1024.)+frac(repeat)*stride;
                float3 scan=tex2Dgrad(_BDScans,coord,ddx(repeat)*stride,ddy(repeat)*stride).rgb;
                float grain=dot(scan,float3(.299,.587,.114));
                float relief=0;
                roughness=.87;
                if(shingle)relief=.20*piece-.22*seams.y-.10*seams.x;
                else if(finish==121){relief=.16*seams.x-.04*seams.y;roughness=.37;}
                else if(finish==122){relief=.14*cos(phase.x*6.283)*smallDetail-.17*seams.y+.12*piece;roughness=.65;}
                else if(finish==125){relief=.10*sin(uv.x*170.+grain*7.)*(1.-smoothstep(.007,.035,fwidth(uv.x))); }
                else if(finish==126){relief=-.36*max(seams.x,seams.y);roughness=.16;}
                else relief=(finish==123?-.13:-.085)*max(seams.x,seams.y)+.045*piece;
                float3 across=slope>.12?float3(-n.z,0,n.x)/max(slope,.001):float3(1,0,0);
                if(finish==122)n=normalize(n+across*.24*sin(phase.x*6.283)*smallDetail);
                if(finish==121)n=normalize(n+across*seams.x*sign(.5-phase.x)*.22);
                c*=1.+relief+(grain-.42)*(finish==126?.06:finish==121?.18:.55);
            }
            // Short crossed wavelets stay local to the water. Filter their
            // normals as a pixel starts to span more than one wave.
            float2 inlandWaterWavelets(float2 p,float t) {
                float2 warped=p+.27*float2(sin(dot(p,float2(.72,.89))-t*.44),
                                          cos(dot(p,float2(-.61,.83))+t*.31));
                float3 phase=float3(dot(warped,float2(3.7,2.4))+t*1.10,
                                    dot(warped,float2(-2.9,4.6))-t*.84,
                                    dot(warped,float2(5.2,-2.2))+t*1.46);
                float3 wave=sin(phase)*(1-smoothstep(.26,1.55,fwidth(phase)));
                return float2(dot(wave,float3(.016,-.012,.010)),
                              dot(wave,float3(.012,.017,-.008)));
            }

            fixed4 frag(Output i):SV_Target {
                float3 n=normalize(i.n);
                float3 c=i.color.rgb;
                int kind=(int)round(i.color.a*255);
                // The saved display layer uses backing and prop modes with a shared light profile.
                int shopProfile=-1;
                bool shopBacking=false;
                if(_BDShopInterior>.5 && kind>=128 && kind<152){
                    shopBacking=kind<140;
                    shopProfile=(kind-128)%12;
                    kind=0;
                }
                bool ocean=kind==127;
                if(ocean)kind=9;
                int roof=kind==27 || (kind>=120 && kind<=126)?kind:0;
                if(kind==0 && _BDLegacyRoof>.5 && n.y>.18)roof=n.y<.95?27:120;
                if(roof!=0)kind=roof==126?23:0;
                bool furnitureTimber=kind==117;
                if(furnitureTimber)kind=0;
                bool surveyedPavers=kind==119;
                bool mineralGround=kind==118;
                if(surveyedPavers)kind=0;
                if(mineralGround)kind=5;
                float gutter=0;
                if(kind==30){
                    gutter=(1-smoothstep(.12,1,i.uv.x))*(.53+.47*hash(floor(i.p.xz*13)));
                    kind=4;i.uv=i.p.xz;
                }
                bool surveyPaint=kind>=96 && kind<=112;
                if(surveyPaint)kind-=32;
                bool blindWall=kind>=64;
                bool upperStyle=blindWall||kind>=32;
                if(blindWall)kind-=64;else if(upperStyle)kind-=32;
                bool home=kind>=14&&kind<=16;
                if(home)kind=kind==14?1:kind==15?3:10;
                bool hanover=kind==24;
                bool ribbon=hanover && i.uv.y<14.1;
                if(hanover)kind=3;
                float dist=distance(_WorldSpaceCameraPos,i.p);
                float litWindow=0;
                float glassMask=0;
                bool facade=(kind>=1 && kind<=3)||kind==10||kind==13;
                float exposedWall=1;
                if(facade && !blindWall) {
                    float2 uv=i.uv/float2(2.85,3.45);
                    float2 q=frac(uv);
                    float2 aa=clamp(fwidth(uv)*.7,.001,.075);
                    float noise=hash(floor(uv)+floor(i.p.xz*.003));
                    float2 low=kind==2 ? float2(.045,.09):home?float2(.26,.16):float2(.20,.18);
                    float2 high=kind==2 ? float2(.955,.93):home?float2(.74,.79):float2(.80,.81);
                    if(ribbon){
                        low=float2(.013,.09);high=float2(.987,.89);
                    }
                    float reveal=boxMask(q,low-.035,high+.035,aa);
                    exposedWall=1-reveal;
                    float pane=boxMask(q,low,high,aa);
                    glassMask=pane;
                    float3 shade=lerp(float3(.19,.29,.33),float3(.43,.56,.58),noise*.69+saturate(i.p.y*.004)*.3);
                    if(hanover)shade*=float3(.71,.73,.80);
                    // Recess a second layer behind the glazing. The jamb becomes visible as the viewer travels along a façade.
                    float3 towards=normalize(_WorldSpaceCameraPos-i.p);
                    float2 slant=float2(dot(towards,cross(n,float3(0,1,0))),towards.y)/max(.28,dot(towards,n));
                    float2 inner=q+clamp(slant,-2.2,2.2)*float2(.075,.06);
                    float room=boxMask(inner,low+.025,high-.025,aa);
                    float blind=step(inner.y,.42+noise*.34)*step(.67,noise);
                    shade*=lerp(.57,1.04,room);shade=lerp(shade,float3(.51,.50,.44),blind*room*.48);
                    shade+=.055*step(.75,frac(q.y*.88+q.x*.31+noise*.4));
                    c=lerp(c,c*.68,reveal);
                    c=lerp(c,shade,pane);
                    if(hanover && !ribbon){
                        float lintel=boxMask(q,float2(.14,high.y),float2(.86,high.y+.056),aa);
                        c=lerp(c,float3(.72,.70,.65),lintel);
                    }
                    litWindow=pane*step(.77,noise)*step(3.45,i.uv.y);
                    float mullion=1-smoothstep(.013,.026+aa.x,abs(q.x-.5));
                    float meeting=1-smoothstep(.009,.017+aa.y,abs(q.y-(home?.46:.54)));
                    float sash=home?meeting:kind==2?mullion*.65:max(meeting*.80,mullion*.58);
                    c=lerp(c,lerp(i.color.rgb*.40,float3(.24,.26,.25),.43),sash*pane);
                    glassMask*=1-.86*sash;
                    c*=1-.085*(1-smoothstep(.018,.034+aa.y,q.y));
                    if(i.uv.y<3.45 && !upperStyle) {
                        float storefront=boxMask(q,float2(.08,.16),float2(.92,.81),aa);
                        glassMask=storefront;
                        c=lerp(i.color.rgb*.88,float3(.19,.285,.285)+noise*.06,storefront);
                        c=lerp(c,float3(.24,.28,.26),storefront*mullion);
                        if(_BDNatural>.5){
                            float2 back=q+clamp(slant,-1.8,1.8)*float2(.14,.10);
                            float interior=boxMask(back,float2(.12,.19),float2(.88,.78),aa);
                            float transom=smoothstep(.62-aa.y,.62+aa.y,q.y);
                            float rail=1-smoothstep(.012,.025+aa.y,abs(q.y-.62));
                            float display=boxMask(back,float2(.20,.20),float2(.78,.31+noise*.15),aa);
                            float3 wall=lerp(float3(.16,.19,.19),float3(.39,.31,.23),noise);
                            float3 shop=lerp(float3(.105,.15,.16),wall,interior);
                            shop+=display*interior*float3(.085,.07,.045);
                            shop=lerp(shop,float3(.33,.41,.42),transom*.52);
                            float frame=saturate(rail+mullion);
                            c=lerp(c,lerp(shop,i.color.rgb*.48,frame),storefront);
                            glassMask=storefront*(1-frame);
                            litWindow=glassMask*interior*lerp(.09,.46,step(.56,noise))*(1-transom*.45);
                        }
                        c*=1-.20*(1-smoothstep(.10,.14,q.y));
                    }
                }
                if(kind==3 && _BDNatural<.5) {
                    float2 brick=i.uv*float2(2.65,4.0);
                    brick.x+=.5*fmod(floor(brick.y),2);
                    float mortar=1-smoothstep(.014,.075,min(frac(brick.x),frac(brick.y)));
                    c=lerp(c,i.color.rgb*1.08,mortar*.29*exposedWall*saturate(1-dist/47));
                }
                if(kind==4 && _BDNatural<.5) {
                    float grain=hash(floor(i.uv*14.0))-.5;
                    c+=grain*.044*saturate(1-dist/26);
                }
                if(kind==5&&!mineralGround) {
                    float2 tile=i.uv/float2(1.55,1.05);
                    float2 footprint=fwidth(tile);
                    tile.x+=.5*fmod(abs(floor(tile.y)),2);
                    float2 gap=.5-abs(frac(tile)-.5);
                    float2 joint=(1-smoothstep(0,.008+footprint,gap))*(1-smoothstep(.06,.32,footprint));
                    float variation=(hash(floor(tile))-.5)*.065;
                    c*=1+variation-.205*max(joint.x,joint.y);
                }
                if(kind==7) c=lerp(float3(.92,.76,.46),float3(.25,.29,.28),step(.5,frac((i.uv.x+i.uv.y)*1.3)));
                if(kind==31){
                    // Painted siding uses a shallow horizontal lap at real plank spacing.
                    float lap=frac(i.uv.y/.155);
                    float seamShade=1-smoothstep(.025,.12+fwidth(lap)*.25,lap);
                    float relief=(.04*lap-.16*seamShade)*saturate(1-dist/95);
                    c=i.color.rgb*(.98+relief+.012*hash(float2(floor(i.uv.y/.155),floor(i.uv.x/6))));
                }
                float roughness=.9;
                float damp=0;
                if(roof!=0)roofSurface(roof,i.p,n,c,roughness);
                if(furnitureTimber){
                    // Local UV.x follows the member. Sample inside a single plank's
                    // width in the scanned tile so only the model supplies board joints.
                    float2 repeat=float2(.5+i.uv.y/1.5,i.uv.x/1.5);
                    float2 stride=float2(496./2048.,496./1024.);
                    float2 coord=float2(.75+8./2048.,8./1024.)+frac(repeat)*stride;
                    float3 scan=tex2Dgrad(_BDScans,coord,ddx(repeat)*stride,ddy(repeat)*stride).rgb;
                    float grain=dot(scan,float3(.299,.587,.114));
                    c*=lerp(1.,clamp(.70+1.8*grain,.72,1.35),1.-smoothstep(28.,65.,dist));
                    roughness=.83;
                }
                if(kind==6&&_BDNatural>.5){
                    float3 turf=tex2D(_BDTurf,i.p.xz*.47).rgb;
                    // Preserve photographic blade contrast. The source has a warm cast
                    // that should not set the hue of ordinary living turf.
                    float blade=dot(turf,float3(.27,.60,.13));
                    float relief=clamp(.68+1.05*blade,.76,1.28);
                    float growth=.96+.045*sin(dot(i.p.xz,float2(.87,.61)))*sin(dot(i.p.xz,float2(-.49,.79)));
                    c=lerp(turf*float3(.74,1,.86),float3(.249,.411,.204)*relief,.88)*growth;
                }
                if(kind==22){
                    float2 grain=float2((i.p.x+i.p.z)*21,i.p.y*1.6);
                    c*=.81+.33*hash(floor(grain));
                }
                if(_BDNatural>.5 && (kind==4||kind==5||kind==11||kind==12||(facade&&kind!=2))) {
                    int tile=kind==4?0:kind==5?1:kind==3?2:kind==1?3:kind==11?4:kind==12?5:kind==13?6:7;
                    float metres=tile==0?2.1:tile==1?2.5:tile==2?1:tile==3?3:tile==4?1.8:tile==5?2.4:tile==6?2:1.5;
                    float2 repeat=i.uv/metres;
                    // Each scan has eight wrapped gutter pixels. Explicit gradients keep mips continuous across tile boundaries.
                    float2 stride=float2(496.0/2048,496.0/1024);
                    float2 coord=float2((tile%4)*.25,(1-tile/4)*.5)+float2(8.0/2048,8.0/1024)+frac(repeat)*stride;
                    float2 gx=ddx(repeat)*stride,gy=ddy(repeat)*stride;
                    float detail=1;
                    if(kind==4)detail=asphaltDetail(gx,gy);
                    float3 albedo=tex2Dgrad(_BDScans,coord,gx,gy).rgb;
                    float3 nr=tex2Dgrad(_BDNormals,coord,gx,gy).rgb;
                    if(kind==4){
                        albedo=lerp(float3(.269,.275,.275),albedo,detail);
                        nr=lerp(float3(.5,.5,.66),nr,detail);
                    }
                    roughness=nr.b;
                    float mask=1-glassMask;
                    float3 tangent=facade?normalize(cross(float3(0,1,0),n)+float3(.00001,0,0)):float3(1,0,0);
                    float3 bitangent=facade?float3(0,1,0):float3(0,0,1);
                    n=normalize(n+((nr.r*2-1)*tangent+(nr.g*2-1)*bitangent)*.72*mask);
                    float3 tint=lerp(float3(1,1,1),i.color.rgb/max(.1,dot(i.color.rgb,float3(.299,.587,.114))),facade?.35:.12);
                    float3 surface=albedo*tint*(tile==7?1.4:1.08);
                    if(facade){
                        // Retain measured masonry detail while allowing the mapped wall
                        // pigment to control the shade of pale and dark brick/stone.
                        float grain=clamp(dot(albedo,float3(.299,.587,.114))/(kind==3?.43:.57),.40,1.65);
                        surface=surveyPaint?i.color.rgb*lerp(1.,grain,.67):lerp(surface,i.color.rgb*grain,.69);
                        if(kind==10){
                            float course=frac(i.uv.y/.17);
                            float seam=(1-smoothstep(.025,.12,course))*saturate(1-dist/42);
                            surface*=1-.18*seam;
                        }
                    }
                    if(kind==5)surface*=c/max(i.color.rgb,.01);
                    if(mineralGround)surface=i.color.rgb*(.79+.38*dot(albedo,float3(.299,.587,.114)));
                    if(facade)surface*=clamp(c/max(i.color.rgb,.01),.68,1.12);
                    c=lerp(c,surface,mask);
                }
                if(kind==4 && _BDNatural>.5){
                    // Dry aggregate and broad patches have different scales. Sample the asphalt tile with explicit mip gradients.
                    float2 p=i.p.xz;
                    float2 rep=float2(.83*p.x+.55*p.y,-.55*p.x+.83*p.y)*.095;
                    float2 size=float2(496./2048.,496./1024.);
                    float2 gx=ddx(rep)*size,gy=ddy(rep)*size;
                    float patchDetail=asphaltDetail(gx,gy);
                    float3 patch=tex2Dgrad(_BDScans,float2(8./2048.,.5+8./1024.)+frac(rep)*size,gx,gy).rgb;
                    patch=lerp(float3(.269,.275,.275),patch,patchDetail);
                    float mottling=dot(patch,float3(.30,.59,.11));
                    c=c*float3(1.09,1.055,1.01)+(.032+.30*(mottling-.25))*float3(1,.97,.91);
                    // World-space patches keep the damp mask continuous between asphalt meshes.
                    UNITY_BRANCH if (_BDNight > .11 && _BDMarking < .5 && n.y > .65 && dist < 61) {
                        float broad=sin(dot(p,float2(.38,.19)))*sin(dot(p,float2(-.21,.64)));
                        float variation=sin(dot(p,float2(.79,-.43)));
                        float patchMask=.49+.25*broad+.12*variation+.28*(mottling-.25);
                        damp=smoothstep(.56,.73,patchMask)*(1-smoothstep(45,61,dist));
                        UNITY_BRANCH if (damp>.004) damp*=BoroughStreetExposure(i.p);
                        c*=1-damp*.19*smoothstep(.11,.78,_BDNight);
                    }
                }
                if(_BDMarking>.5){
                    float2 repeat=i.p.xz*.94;
                    float2 size=float2(496./2048.,496./1024.);
                    float aggregate=tex2Dgrad(_BDScans,float2(8./2048.,.5+8./1024.)+frac(repeat)*size,ddx(repeat)*size,ddy(repeat)*size).r;
                    c*=clamp(.78+.54*aggregate,.77,1.);
                }
                c*=1-gutter*float3(.22,.28,.33);
                if(surveyedPavers){
                    // Real-scale running bond. Filter narrow joints at distance.
                    float2 unit=i.p.xz/float2(.205,.105);
                    unit.x+=.5*fmod(abs(floor(unit.y)),2);
                    float2 edge=(.5-abs(frac(unit)-.5))*float2(.205,.105);
                    float joint=min(edge.x,edge.y);
                    float aa=max(.0007,fwidth(joint));
                    float stone=smoothstep(.002-aa,.0035+aa,joint);
                    float detail=1-smoothstep(.25,1.0,max(fwidth(unit.x),fwidth(unit.y)));
                    float block=.94+.12*hash(floor(unit));
                    float grain=.98+.04*hash(floor(i.p.xz*112));
                    float3 grout=i.color.rgb*.66;
                    c=lerp(i.color.rgb,lerp(grout,i.color.rgb*block*grain,stone),detail);
                }
                float3 viewDir=normalize(_WorldSpaceCameraPos-i.p);
                bool inlandWater=kind==9 && !ocean;
                float inlandFresnel=0;
                if(ocean){
                    float2 ripples=i.p.xz*float2(1.3,2.1);
                    float t=_Time.y;
                    n=normalize(float3(.052*sin(ripples.x+ripples.y*.35+t*1.2),1,.085*sin(ripples.y-ripples.x*.61-t*.9)));
                    n=normalize(n+float3(.13*sin(i.p.x*.19+i.p.z*.09+t*.72),0,.13*cos(i.p.z*.24+t*.61)));
                    float fresnel=pow(1-saturate(dot(n,viewDir)),3);
                    c=lerp(float3(.055,.20,.27),float3(.48,.62,.67),.20+fresnel*.76);
                }else if(inlandWater){
                    // Grazing colour follows the real surface, while the
                    // small waves disturb only its lighting and reflection.
                    inlandFresnel=pow(1-saturate(dot(n,viewDir)),3);
                    float2 ripple=inlandWaterWavelets(i.p.xz,_Time.y);
                    n=normalize(n+float3(ripple.x,0,ripple.y));
                    c=lerp(float3(.095,.235,.23),float3(.46,.58,.60),.17+inlandFresnel*.67);
                }
                float sun=dot(n,normalize(_WorldSpaceLightPos0.xyz));
                float3 tone=lerp(float3(.70,.78,.91),float3(1.13,1.025,.875),smoothstep(-.12,.49,sun));
                float shadow=SHADOW_ATTENUATION(i);
                float3 baseColor=c;
                float3 day=c*tone*lerp(float3(.75,.82,.93),float3(1,1,1),shadow);
                if(_BDNatural>.5){
                    float hemisphere=saturate(n.y*.5+.5);
                    float3 ambient=lerp(float3(.53,.50,.465),float3(.74,.80,.86),hemisphere);
                    day=c*(ambient+_LightColor0.rgb*(.53*saturate(sun)*shadow));
                    float spec=pow(saturate(dot(n,normalize(viewDir+normalize(_WorldSpaceLightPos0.xyz)))),
                                   inlandWater?54:kind==9?92:60);
                    day+=_LightColor0.rgb*spec*shadow*(inlandWater?.22:kind==9?.65:glassMask*.29+.12*(1-roughness));
                    UNITY_BRANCH if(inlandWater && _BDProbeWeight>.001){
                        float3 reflected=texCUBElod(_BDStreetProbe,float4(reflect(-viewDir,n),3.1)).rgb;
                        day=lerp(day,reflected*float3(.76,.88,.89),_BDProbeWeight*(.05+.25*inlandFresnel));
                    }
                    if(kind==17 || kind==18){
                        float3 metalSky=texCUBElod(_BDStreetProbe,float4(reflect(-viewDir,n),3.0)).rgb;
                        day+=_LightColor0.rgb*spec*shadow*.30 + metalSky*c*(_BDProbeWeight*.25);
                    }
                }
                if(facade){
                    float height=smoothstep(.3,14,i.p.y);
                    day*=lerp(float3(.88,.87,.84),float3(1.035,1.024,1),height);
                    float3 view=normalize(_WorldSpaceCameraPos-i.p);
                    float3 r=reflect(-view,n);
                    float3 reflection=texCUBElod(_BDStreetProbe,float4(r,kind==2?1.65:2.6)).rgb;
                    day=lerp(day,reflection*float3(.85,.98,1.025),_BDProbeWeight*glassMask*(.14+.28*pow(1-saturate(dot(n,view)),2)));
                }
                if(kind==23 || kind==28){
                    float3 r=reflect(-viewDir,n);
                    float3 sky=texCUBElod(_BDStreetProbe,float4(r,1.45)).rgb;
                    float facing=1-saturate(dot(viewDir,n));
                    day=lerp(day,sky*float3(.83,.91,.92),_BDProbeWeight*(.28+.40*facing*facing));
                    day+=.024*smoothstep(1.5,8,i.uv.y);
                    if(kind==28)litWindow=.62;
                }
                float3 moon=c*lerp(float3(.14,.19,.29),float3(.35,.41,.56),saturate(sun)*shadow);
                c=lerp(day,moon,_BDNight)+baseColor*BoroughLocalLight(i.p,n);
                UNITY_BRANCH if (dist < 76 && _BDShopInterior<.5) c+=baseColor*BoroughShopSpill(i.p,n);
                UNITY_BRANCH if (damp>.004) {
                    float roadRoughness=lerp(.67,.22,damp);
                    // Water fills microtexture without flattening the grade or camber.
                    float3 streetNormal=normalize(lerp(n,normalize(i.n),.80*damp));
                    float graze=1-saturate(dot(streetNormal,viewDir));
                    float3 sky=texCUBElod(_BDStreetProbe,float4(reflect(-viewDir,streetNormal),3.1)).rgb;
                    c+=sky*_BDProbeWeight*damp*graze*graze*.18*smoothstep(.11,.78,_BDNight);
                    UNITY_BRANCH if (_BDNight>.16)
                        c+=BoroughDampHighlights(i.p,streetNormal,viewDir,damp,roadRoughness);
                }
                if(n.y>.7){
                    [unroll] for(int j=0;j<2;j++){
                        float3 gap=i.p-_BDVehicleCenters[j].xyz;
                        float2 f=_BDVehicleAxes[j].xy;
                        float2 local=float2(dot(gap.xz,float2(f.y,-f.x)),dot(gap.xz,f));
                        local.y/=max(.1,_BDVehicleAxes[j].z);
                        float2 d=abs(local);
                        float4 dents=_BDVehicleDents[j];
                        float side=local.x<0?dents.z:dents.w;
                        float end=local.y>0?.36*dents.x:.34*dents.y;
                        float fade=1-smoothstep(.13,1.4,abs(gap.y));
                        float body=1-smoothstep(.55,1.15,length(d/float2(1.17-.23*side,2.69-end)));
                        float tire=1-smoothstep(.06,.43,length(d-float2(.8,1.29)));
                        c*=1-_BDVehicleCenters[j].w*fade*max(body*.41,tire*.56);
                    }
                }
                c+=_BDNight*litWindow*float3(.68,.45,.22);
                if (_BDShopInterior>.5) {
                    float interior=smoothstep(.10,.76,_BDNight)*(1-smoothstep(49,68,dist));
                    float strength=shopProfile>=0?.19+.15*(shopProfile%4):.44;
                    float warmth=shopProfile>=0?(shopProfile/4)*.5:.5;
                    // Keep contrast between the softly lit wall and the furniture in front of it.
                    float bounce=shopBacking?lerp(.83,1.20,smoothstep(.75,2.65,i.uv.y)):(.67+.25*saturate(n.y));
                    c+=interior*baseColor*BoroughShopTint(warmth)*strength*bounce;
                }
                if(kind==25) c=i.color.rgb*lerp(1.08,1.35,_BDNight);
                if(kind==8) c=lerp(c,float3(1,.86,.54),_BDNight*(1-_BDBrokenLamp));
                // Atmospheric perspective is applied with scene depth in CityFilm.
                return fixed4(c,1);
            }
            ENDCG
        }
        UsePass "Legacy Shaders/VertexLit/SHADOWCASTER"
    }
    FallBack "Diffuse"
}

