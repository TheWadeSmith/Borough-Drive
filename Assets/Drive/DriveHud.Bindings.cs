using UnityEngine;

public partial class DriveHud
{
    int bindingsPage;
    bool? previewPad;
    static readonly string[] BindingPages={"Driving","On foot & seats","Flight","Map & navigation","Driver career","Menus & text"};
    void ChangeBindingPage(int step){bindingsPage=(bindingsPage+step+BindingPages.Length)%BindingPages.Length;}
    void DrawBindings(float left,float top,float sw){
        bool pad=previewPad??BoroughPad.Active;
        Row(0,new Rect(left,top,sw*.57f,38),BindingPages[bindingsPage],(bindingsPage+1)+" / "+BindingPages.Length);
        Row(1,new Rect(left+sw*.59f,top,sw*.41f,38),pad?"Controller":"Keyboard / mouse");
        float y=top+49;
        if(bindingsPage==2){DrawFlightControls(left,y,sw,pad);return;}
        void Binding(string action,string keyboard,string gamepad){
            Label(left+4,y,sw*.49f,30,action,17,MenuText);
            Label(left+sw*.46f,y,sw*.53f-4,30,pad?gamepad:keyboard,16,GlassPanel.Seafoam,false,TextAnchor.MiddleRight);
            Box(left,y+31,sw,1,new Color(.68f,.82f,.87f,.16f));y+=33;
        }
        string south=BoroughPad.South,east=BoroughPad.East,west=BoroughPad.West,north=BoroughPad.North,rb=BoroughPad.RB,lb=BoroughPad.LB;
        bool sony=BoroughPad.Device is UnityEngine.InputSystem.DualShock.DualShockGamepad;
        string rt=sony?"R2":"RT",lt=sony?"L2":"LT";
        switch(bindingsPage){
            case 0:
                Binding("Accelerate / brake or reverse","W / S",rt+" / "+lt);
                Binding("Steer / handbrake","A, D / Space","Left stick / "+south);
                Binding("Look around","Hold RMB or Q, E","Right stick");
                Binding("Camera / repair","C / R",east+" / "+north);
                Binding("Horn / lights","B / H","L3 / D-pad right");
                Binding("Get out / take a driver’s seat","F",west);
                Binding("Unstuck","U","Menu → Drive → Unstuck");
                Binding("Spawn / tune a vehicle (Sandbox)","Esc → Vehicle","Menu → Vehicle");
                break;
            case 1:
                Binding("Walk / look","WASD / mouse","Left stick / right stick");
                Binding("Sprint / jump","Shift / Space","L3 / R3");
                Binding("Driver door / passenger door","F / G",west+" / D-pad up");
                Binding("Leave passenger seat / request stop","G","D-pad up");
                Binding("Passenger camera","C",east);
                Binding("Choose equipment","Hold Tab, aim, release","Hold "+lb+", right stick, release");
                Binding("Draw / stow","H","D-pad down");
                Binding("Aim or parry / use equipped tool","RMB / LMB",lt+" / "+rt);
                Binding("Reload / revive","R",north);
                Binding("Start pulse course","E",south);
                break;
            case 3:
                Binding("Open / close atlas","M",BoroughPad.Map+" / "+east);
                Binding("Pan","Arrow keys or drag","Right stick");
                Binding("Zoom","Scroll or + / −",rb+" / "+lb);
                Binding("Follow player","F","R3");
                Binding("Set / clear GPS waypoint","P or right-click","Center map, press "+west);
                Binding("Move to a map position","Click","Center map, press "+south);
                Binding("Travel to another district","Esc → World → Travel","Menu → World → Travel");
                break;
            case 4:
                Binding("Open phone / glance","J","D-pad left");
                Binding("Choose phone app","Q / E",BoroughPad.LB+" / "+BoroughPad.RB);
                Binding("Move / select / back","Arrows / Enter / Esc","D-pad / "+south+" / "+east);
                Binding("Accept offer","1, 2, 3 or click","Choose row, press "+south);
                Binding("Pick up / drop off","Y",rb);
                Binding("Choose active job","N or click job","Phone → Jobs");
                Binding("Minimize / expand HUD","F2","Hold D-pad left");
                Binding("Surrender when stopped","K","Phone → Jobs → Surrender");
                Binding("View report / start morning","Phone → Bank","Choose row, press "+south);
                Binding("Campaign / Free play / Sandbox","Esc → World → Session mode","Menu → World → Session mode");
                break;
            case 5:
                Binding("Open / resume pause menu","Esc","Menu");
                Binding("Move / adjust","Arrow keys","D-pad or left stick");
                Binding("Select / back","Enter / Esc",south+" / "+east);
                Binding("Previous / next tab","Tab for next",lb+" / "+rb);
                Binding("Page travel list","Left / right","D-pad left / right");
                Binding("Open an editable field","Click field","Choose field, press "+south);
                Binding("Type / space / erase","Keyboard",south+" / "+north+" / "+west);
                Binding("Finish / cancel typing","Enter / Esc","Menu / "+east);
                Binding("Scroll build activity","Mouse wheel","Right stick");
                break;
        }
    }
}
