package com.milvasoft.milvaion.worker;

/**
 * A resumed occurrence made a different durable call than the one recorded at the same position, or a recorded step
 * result cannot be read as the type the code asks for. The occurrence fails permanently.
 */
public final class NonDeterministicReplayException extends PermanentJobException {
    NonDeterministicReplayException(String message) {
        super(message);
    }
}
