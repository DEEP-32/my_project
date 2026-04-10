using Sandbox.Diagnostics;

namespace MyGame.Player;

public sealed class PlayerController : Component
{
	[Property, Group( "Settings" )] public float MaxSpeed { get; set; } = 200f;        // CS-like speed (default was way too low)
	[Property, Group( "Settings" )] public float GroundAcceleration { get; set; } = 12f; // main tuning knob
	[Property, Group( "Settings" )] public float JumpStrength { get; set; } = 400f;

	[Property, Group( "Curves" )] public Curve AccelerationCurve { get; set; }   // ramp-up feel
	[Property, Group( "Curves" )] public Curve FrictionCurve { get; set; }       // stopping feel

	[Property] public CharacterController Controller { get; set; }

	private float accelTime = 0f;

	protected override void OnFixedUpdate()
	{
		if ( Controller == null || IsProxy ) return;

		var input = Input.AnalogMove;
		var wishDir = (WorldRotation * new Vector3( -input.y, input.x, 0 )).Normal;
		bool hasInput = !wishDir.IsNearlyZero();

		// ==================== 1. FRICTION ====================
		if ( Controller.IsOnGround && Controller.Velocity.Length > 0.1f )
		{
			float speedPct = Controller.Velocity.Length / MaxSpeed;
			float friction = hasInput
				? .5f                                      // light friction while moving (keeps momentum for strafe)
				: FrictionCurve.Evaluate( speedPct ) * 2.0f;  // strong stop when no input

			Controller.ApplyFriction( friction );
		}
		else if ( Controller.Velocity.Length <= 0.1f )
		{
			Controller.Velocity = Vector3.Zero;
		}

		// ==================== 2. ACCELERATION (CS style) ====================
		if ( hasInput )
		{
			accelTime = MathX.Clamp( accelTime + Time.Delta, 0, 1 );
			float curve = AccelerationCurve.Evaluate( accelTime );

			float accelThisFrame = GroundAcceleration * curve;

			// Classic CS/Source accelerate in wish direction only
			float currentSpeedInWishDir = Vector3.Dot( Controller.Velocity, wishDir );
			float addSpeed = accelThisFrame * Time.Delta * (MaxSpeed - currentSpeedInWishDir);

			if ( addSpeed > 0f )
			{
				Controller.Velocity += wishDir * addSpeed;
			}
		}
		else
		{
			accelTime = 0f;
		}

		// ==================== 3. FINAL MOVE ====================
		Controller.Move();

		// Optional debug (remove later)
		 Log.Info($"WishDir: {wishDir} | Speed: {Controller.Velocity.Length:0.0} | AccelTime: {accelTime:0.00}");
	}
}
